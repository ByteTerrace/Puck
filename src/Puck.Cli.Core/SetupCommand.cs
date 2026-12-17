using System.CommandLine;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Puck.Abstractions;
using Puck.Confinement;
using Puck.Hosting;

namespace Puck.Cli;

/// <summary><c>puck setup</c>: prepares one checkout or worktree for agents and commits, idempotently. It links
/// <c>.agents/skills</c> to the checkout's <c>.claude/skills</c>, so Codex discovers the skills Claude Code and
/// Antigravity read, and points git's <c>core.hooksPath</c> at the tracked <c>.githooks</c>, so the hooks that guard
/// <c>main</c> run. Neither step replaces something it did not make.</summary>
public static partial class SetupCommand {
    private const string Verb = "setup";
    /// <summary>The tracked hooks directory, as <c>core.hooksPath</c> names it: relative, so every worktree runs its own
    /// checkout's hooks.</summary>
    public const string HooksPath = ".githooks";

    /// <summary>Creates <c>puck setup</c>.</summary>
    /// <returns>The command.</returns>
    public static Command Create() {
        var check = CliOptions.Check(description: "Inspect the skills link and core.hooksPath without changing either; exit 1 when one is not set up.");
        var launcher = new Option<string?>("--launcher") { Description = "Install or refresh the native puck launcher in this PATH directory." };
        var command = new Command(description: "Prepare this checkout for agents and commits: link .agents/skills to .claude/skills and point core.hooksPath at .githooks.", name: Verb) { check, launcher };

        command.Detail(detail: """
            Use: puck setup [--check | --launcher <directory>]
            --launcher installs the PATH command only. It publishes the native reader and keeps a build
            helper beside it for cache misses. Repeat only when the launcher protocol changes.
            Run it once in each checkout or worktree. It creates .agents/skills pointing at the checkout's
            .claude/skills (a junction on Windows, made without a shell; a directory symbolic link elsewhere),
            so Codex discovers the skills Claude Code and Antigravity read, and sets the repository's local
            core.hooksPath to .githooks, so the tracked hooks run (they refuse a direct push to main, a force
            push and Co-Authored-By trailers). Git keeps that setting in the repository's own configuration,
            which every worktree shares, and each worktree resolves the relative path against itself.
            A correct link and setting are left alone, so it is safe to run again. An ordinary file or directory
            at .agents/skills, a link aimed elsewhere, or a local core.hooksPath naming another directory is
            refused and left as it is; so is a checkout with no .claude/skills or no .githooks. It never edits
            home configuration, global git configuration or hook trust.
            Exit codes: 0 set up (with --check: already set up); 1 --check found the link or the setting
            missing or wrong; 2 refused (something was in the way, or git could not be asked).
            """);
        command.SetAction(action: (parse, cancellationToken) => (parse.GetValue(option: launcher) is { } directory)
            ? InstallAsync(root: RepositoryPaths.RequireRoot(), directory: directory, check: parse.GetValue(option: check), cancellationToken: cancellationToken)
            : RunAsync(cancellationToken: cancellationToken, check: parse.GetValue(option: check), root: RepositoryPaths.RequireRoot()));

        return command;
    }
    // The PATH image can be mapped for hours. AtomicFile moves a mapped image aside on Windows.
    // Never overwrite an earlier helper: a concurrent cold launch can still be using it.
    private static async Task<int> InstallAsync(string root, string directory, bool check, CancellationToken cancellationToken) {
        if (check) { return CliExit.Refuse(verb: Verb, what: "--launcher", why: "cannot be combined with --check"); }
        var target = Path.GetFullPath(path: directory);
        var executable = InstallLayout.ExecutableFileName(name: "puck");
        var destination = Path.Combine(path1: target, path2: executable);
        var pointer = Path.Combine(path1: target, path2: "puck-helper");

        if (PuckPaths.IsWithin(path: target, root: AppContext.BaseDirectory) ||
            (File.Exists(path: pointer) ? !Guid.TryParseExact(input: File.ReadAllText(path: pointer).Trim(), format: "N", result: out _) : File.Exists(path: destination))) {
            return CliExit.Refuse(verb: Verb, what: target, why: "choose a separate PATH directory without an existing command");
        }
        using var slot = await CliLease.AcquireAsync(name: "build", ancestor: ProcessInspection.IsAncestor, checkout: root, holder: "puck setup",
            root: await CliLease.RootAsync(checkout: root, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false),
            cancellationToken: cancellationToken, clock: TimeProvider.System, wait: CliLease.DefaultWait).ConfigureAwait(continueOnCapturedContext: false);
        using var staging = RunDirectory.Create(prefix: "puck-launcher-", keepOnFailure: false);

        // File-based apps accept SDK switches only. Directory.Build.rsp already disables node reuse.
        var publish = await CliProcess.RunAsync(fileName: "dotnet", workingDirectory: root, capture: false, cancellationToken: cancellationToken,
            arguments: ["publish", "build/puck.cs", "-c", "Release", "--output", staging.Path]).ConfigureAwait(continueOnCapturedContext: false);

        if (publish.ExitCode != 0) { return publish.ExitCode; }
        var version = Guid.NewGuid().ToString(format: "N");

        _ = CliFiles.CopyDirectory(source: AppContext.BaseDirectory, destination: Path.Combine(path1: target, path2: version), intoEmpty: true);
        AtomicFile.WriteAllText(path: pointer, contents: version);
        _ = AtomicFile.CopyIfChanged(source: Path.Combine(path1: staging.Path, path2: executable), destination: destination);
        Console.Out.WriteLine(value: $"setup: installed {destination}. Put {target} first on PATH.");
        return CliExit.Success;
    }

    /// <summary>Sets up, or with <paramref name="check"/> inspects, the skills link and the hooks path of one checkout.</summary>
    /// <param name="root">The checkout's top level.</param>
    /// <param name="check">Whether to inspect without writing.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns><see cref="CliExit.Success"/> when both are set up; <see cref="CliExit.Failed"/> when
    /// <paramref name="check"/> finds either missing or wrong; <see cref="CliExit.Refused"/> when something is in the
    /// way or git cannot be asked.</returns>
    public static async Task<int> RunAsync(string root, bool check, CancellationToken cancellationToken = default) {
        var link = Link(check: check, root: root);
        var hooks = await HooksAsync(cancellationToken: cancellationToken, check: check, root: root).ConfigureAwait(continueOnCapturedContext: false);

        return Math.Max(val1: link, val2: hooks);
    }

    // What one step found wrong: under --check it is drift (1); a step that cannot set itself up is refused (2).
    private static int Wrong(bool check, string what, string why) {
        _ = CliExit.Refuse(verb: Verb, what: what, why: why);

        return (check ? CliExit.Failed : CliExit.Refused);
    }

    /// <summary>Creates or checks the one skills link without replacing existing content.</summary>
    private static int Link(string root, bool check) {
        var target = Path.GetFullPath(path: Path.Combine(path1: root, path2: ".claude", path3: "skills"));
        var path = Path.GetFullPath(path: Path.Combine(path1: root, path2: ".agents", path3: "skills"));
        var display = CliPaths.ToDisplay(fullPath: path);

        if (!Directory.Exists(path: target)) { return Wrong(check: check, what: CliPaths.ToDisplay(fullPath: target), why: "the checkout has no .claude/skills directory."); }
        if (new DirectoryInfo(path: path).LinkTarget is { } existing) {
            var resolved = Path.GetFullPath(path: existing, basePath: Path.GetDirectoryName(path: path)!);

            if (!PuckPaths.Comparer.Equals(x: Path.TrimEndingDirectorySeparator(path: resolved), y: Path.TrimEndingDirectorySeparator(path: target))) {
                return Wrong(check: check, what: display, why: "the existing link points elsewhere; it was not replaced.");
            }
        } else if (Path.Exists(path: path)) {
            return Wrong(check: check, what: display, why: "an ordinary file or directory already exists; it was not replaced.");
        } else if (check) {
            return Wrong(check: check, what: display, why: "the skills link is missing; run puck setup.");
        } else {
            try {
                _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: path)!);
                if (OperatingSystem.IsWindows()) {
                    CreateJunction(link: path, target: target);
                } else {
                    _ = Directory.CreateSymbolicLink(path: path, pathToTarget: target);
                }
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                return CliExit.Refuse(verb: Verb, what: display, why: exception.Message);
            }

            return Link(check: true, root: root);
        }
        Console.Out.WriteLine(value: "setup: .agents/skills -> .claude/skills (this checkout).");

        return CliExit.Success;
    }

    /// <summary>Sets or checks the repository's local <c>core.hooksPath</c> without replacing another directory.</summary>
    private static async Task<int> HooksAsync(string root, bool check, CancellationToken cancellationToken) {
        const string What = "core.hooksPath";
        var hooks = Path.GetFullPath(path: Path.Combine(path1: root, path2: HooksPath));

        if (!Directory.Exists(path: hooks)) { return Wrong(check: check, what: CliPaths.ToDisplay(fullPath: hooks), why: "the checkout has no .githooks directory."); }
        var read = await CliGit.RunAsync(arguments: ["config", "--local", "--get", What], cancellationToken: cancellationToken, repository: root).ConfigureAwait(continueOnCapturedContext: false);

        if (read.ExitCode is not (0 or 1)) { return CliExit.Refuse(verb: Verb, what: What, why: $"git config exited {read.ExitCode}: {read.Stderr.Trim()}"); }
        if (read.ExitCode == 0) {
            var value = read.Stdout.Trim();

            if (!PuckPaths.Comparer.Equals(x: Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: value, basePath: root)), y: hooks)) {
                return Wrong(check: check, what: What, why: $"is {value}; it was not replaced.");
            }
        } else if (check) {
            return Wrong(check: check, what: What, why: $"is not set, so the tracked hooks in {HooksPath} do not run; run puck setup.");
        } else {
            var write = await CliGit.RunAsync(arguments: ["config", "--local", What, HooksPath], cancellationToken: cancellationToken, repository: root).ConfigureAwait(continueOnCapturedContext: false);

            if (write.ExitCode != 0) { return CliExit.Refuse(verb: Verb, what: What, why: $"git config exited {write.ExitCode}: {write.Stderr.Trim()}"); }
        }
        Console.Out.WriteLine(value: $"setup: core.hooksPath = {HooksPath} (this repository's configuration).");

        return CliExit.Success;
    }

    // An NTFS junction, which needs neither a privilege nor Developer Mode, unlike a directory symbolic link: an empty
    // directory turned into a mount-point reparse point. The buffer is the tag, the data length, a reserved word, then the
    // substitute and print names' offsets and lengths in bytes, then the two names, each with a terminating null.
    private static void CreateJunction(string link, string target) {
        const uint BackupSemantics = 0x02000000;
        const uint OpenReparsePoint = 0x00200000;
        const uint SetReparsePoint = 0x000900A4;
        const uint GenericWrite = 0x40000000;
        const uint MountPointTag = 0xA0000003;
        const uint OpenExisting = 3;
        const uint ShareAll = 7;

        _ = Directory.CreateDirectory(path: link);
        try {
            using var handle = OpenDirectory(access: GenericWrite, disposition: OpenExisting, flags: (BackupSemantics | OpenReparsePoint), name: link, security: 0, share: ShareAll, template: 0);

            if (handle.IsInvalid) { throw new IOException(message: $"'{link}' cannot be opened to make a junction (Win32 error {Marshal.GetLastPInvokeError()})."); }
            var substitute = Encoding.Unicode.GetBytes(s: (@"\??\" + target));
            var print = Encoding.Unicode.GetBytes(s: target);
            var buffer = new byte[((20 + substitute.Length) + print.Length)];

            _ = BitConverter.TryWriteBytes(destination: buffer.AsSpan(start: 0), value: MountPointTag);
            _ = BitConverter.TryWriteBytes(destination: buffer.AsSpan(start: 4), value: checked((ushort)(buffer.Length - 8)));
            _ = BitConverter.TryWriteBytes(destination: buffer.AsSpan(start: 10), value: checked((ushort)substitute.Length));
            _ = BitConverter.TryWriteBytes(destination: buffer.AsSpan(start: 12), value: checked((ushort)(substitute.Length + 2)));
            _ = BitConverter.TryWriteBytes(destination: buffer.AsSpan(start: 14), value: checked((ushort)print.Length));
            substitute.CopyTo(array: buffer, index: 16);
            print.CopyTo(array: buffer, index: (18 + substitute.Length));
            if (!DeviceIoControl(code: SetReparsePoint, handle: handle, input: buffer, inputSize: ((uint)buffer.Length), output: 0, outputSize: 0, overlapped: 0, returned: out _)) {
                throw new IOException(message: $"'{link}' cannot be made a junction to '{target}' (Win32 error {Marshal.GetLastPInvokeError()}).");
            }
        } catch {
            // The directory this step made is empty: remove it, so a failed setup leaves nothing a rerun would refuse.
            Directory.Delete(path: link);
            throw;
        }
    }
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle OpenDirectory(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [LibraryImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputSize, nint output, uint outputSize, out uint returned, nint overlapped);
}
