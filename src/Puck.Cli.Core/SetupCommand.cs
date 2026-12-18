using System.CommandLine;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Puck.Abstractions;

namespace Puck.Cli;

/// <summary><c>puck setup</c>: prepares one checkout or worktree for agents and commits, idempotently. It links
/// <c>.agents/skills</c> to the checkout's <c>.claude/skills</c>, so Codex discovers the skills Claude Code and
/// Antigravity read, points git's <c>core.hooksPath</c> at the tracked <c>.githooks</c>, so the hooks that guard
/// <c>main</c> run, and enrolls the checkout's repository for this user (<see cref="WorldFolderTrust"/>), so every Puck
/// host may build its Rust guests and load the extensions installed in it. No step replaces something it did not make.</summary>
public static partial class SetupCommand {
    private const string Verb = "setup";

    /// <summary>The tracked hooks directory, as <c>core.hooksPath</c> names it: relative, so every worktree runs its own
    /// checkout's hooks.</summary>
    public const string HooksPath = ".githooks";

    /// <summary>Creates <c>puck setup</c>.</summary>
    /// <param name="installLauncher">Installs the PATH launcher from the checkout into a directory: the checkout, the
    /// directory and the cancellation token in, the exit code out.</param>
    /// <returns>The command.</returns>
    public static Command Create(Func<string, string, CancellationToken, Task<int>> installLauncher) {
        var check = CliOptions.Check(description: "Inspect the skills link, core.hooksPath, its commit hook and the enrolment without changing any; exit 1 when one is not set up.");
        var withdraw = new Option<bool>("--withdraw") { Description = "Take back this repository's enrolment for your user account, and do nothing else." };
        var launcher = new Option<string?>("--launcher") { Description = "Install or refresh the native puck launcher in this PATH directory." };
        var command = new Command(description: "Prepare this checkout for agents and commits: link .agents/skills to .claude/skills, point core.hooksPath at .githooks, and enroll the repository.", name: Verb) { check, launcher, withdraw };

        command.Detail(detail: """
            Use: puck setup [--check | --launcher <directory> | --withdraw]
            --launcher installs the PATH command only: the native reader, and beside it this CLI as the build
            helper a cache miss falls back to. Repeat only when the launcher protocol changes.
            Run it once in each checkout or worktree. It creates .agents/skills pointing at the checkout's
            .claude/skills (a junction on Windows, made without a shell; a directory symbolic link elsewhere),
            so Codex discovers the skills Claude Code and Antigravity read, and sets the repository's local
            core.hooksPath to .githooks, so the tracked hooks run (they refuse a direct push to main, a force
            push and Co-Authored-By trailers). Git keeps that setting in the repository's own configuration,
            which every worktree shares, and each worktree resolves the relative path against itself. It then
            runs the commit hook once, since git refuses every commit while the hook cannot start.
            It also enrolls the repository for your user account: every Puck engine you run may then build the Rust
            guests under its wasm/ and load the native extensions installed in its extensions/. All its worktrees
            are covered, new ones included, and no other folder is. An engine built in a checkout trusts that
            checkout without this. --withdraw takes the enrolment back.
            A correct link and setting are left alone, so it is safe to run again. An ordinary file or directory
            at .agents/skills, a link aimed elsewhere, or a local core.hooksPath naming another directory is
            refused and left as it is; so is a checkout with no .claude/skills or no .githooks. It never edits
            home configuration, global git configuration or hook trust.
            Exit codes: 0 set up (with --check: already set up); 1 --check found the link or the setting
            missing or wrong, or a commit hook that cannot run; 2 refused (something was in the way, the commit
            hook cannot run, or git could not be asked).
            """);
        command.SetAction(action: (parse, cancellationToken) => (parse.GetValue(option: withdraw)
            ? ((parse.GetValue(option: check) || (parse.GetValue(option: launcher) is not null))
                ? Task.FromResult(result: CliExit.Refuse(verb: Verb, what: "--withdraw", why: "cannot be combined with another option"))
                : Task.FromResult(result: Withdraw(root: RepositoryPaths.RequireRoot(), trust: WorldFolderTrust.Process)))
            : ((parse.GetValue(option: launcher) is { } directory)
            ? (parse.GetValue(option: check)
                ? Task.FromResult(result: CliExit.Refuse(verb: Verb, what: "--launcher", why: "cannot be combined with --check"))
                : installLauncher(arg1: RepositoryPaths.RequireRoot(), arg2: directory, arg3: cancellationToken))
            : RunAsync(cancellationToken: cancellationToken, check: parse.GetValue(option: check), root: RepositoryPaths.RequireRoot(), trust: WorldFolderTrust.Process))));

        return command;
    }
    /// <summary>Sets up, or with <paramref name="check"/> inspects, the skills link, the hooks path and the enrolment of one
    /// checkout.</summary>
    /// <param name="root">The checkout's top level.</param>
    /// <param name="trust">The user's enrolments, or <see langword="null"/> to leave them alone: a worktree made for an
    /// agent is trusted as its repository already is, and an agent enrolls nothing on the person's behalf.</param>
    /// <param name="check">Whether to inspect without writing.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns><see cref="CliExit.Success"/> when all are set up; <see cref="CliExit.Failed"/> when
    /// <paramref name="check"/> finds one missing or wrong; <see cref="CliExit.Refused"/> when something is in the
    /// way or git cannot be asked.</returns>
    public static async Task<int> RunAsync(string root, bool check, WorldFolderTrust? trust, CancellationToken cancellationToken = default) {
        var link = Link(check: check, root: root);
        var hooks = await HooksAsync(cancellationToken: cancellationToken, check: check, root: root).ConfigureAwait(continueOnCapturedContext: false);

        return Math.Max(val1: Math.Max(val1: link, val2: hooks), val2: ((trust is null) ? CliExit.Success : Enroll(check: check, root: root, trust: trust)));
    }

    private static int Enroll(string root, bool check, WorldFolderTrust trust) {
        const string What = "the enrolment";

        if (check) {
            if (!trust.IsEnrolled(checkout: root)) { return Wrong(check: check, what: What, why: "this repository is not enrolled for your user account; run puck setup."); }
            Console.Out.WriteLine(value: "setup: this repository is enrolled.");

            return CliExit.Success;
        }
        try {
            Console.Out.WriteLine(value: $"setup: enrolled {trust.Enroll(checkout: root)}: engines you run may build its Rust guests and load its extensions (puck setup --withdraw takes it back).");
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) {
            return CliExit.Refuse(verb: Verb, what: What, why: error.Message);
        }

        return CliExit.Success;
    }
    private static int Withdraw(string root, WorldFolderTrust trust) {
        try {
            trust.Withdraw(checkout: root);
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) {
            return CliExit.Refuse(verb: Verb, what: "--withdraw", why: error.Message);
        }
        Console.Out.WriteLine(value: "setup: this repository is no longer enrolled. An engine built in one of its checkouts still trusts that repository, whose code it is.");

        return CliExit.Success;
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
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                return CliExit.Refuse(verb: Verb, what: display, why: exception.Message);
            }

            return Link(check: true, root: root);
        }
        Console.Out.WriteLine(value: "setup: .agents/skills -> .claude/skills (this checkout).");

        return CliExit.Success;
    }
    /// <summary>Sets or checks the repository's local <c>core.hooksPath</c> without replacing another directory, and runs
    /// the commit hook it names.</summary>
    private static async Task<int> HooksAsync(string root, bool check, CancellationToken cancellationToken) {
        const string What = "core.hooksPath";
        var hooks = Path.GetFullPath(path: Path.Combine(path1: root, path2: HooksPath));

        if (!Directory.Exists(path: hooks)) { return Wrong(check: check, what: CliPaths.ToDisplay(fullPath: hooks), why: "the checkout has no .githooks directory."); }
        var read = await CliGit.RunAsync(arguments: ["config", "--local", "--get", What], cancellationToken: cancellationToken, repository: root).ConfigureAwait(continueOnCapturedContext: false);

        if (read.ExitCode is not (0 or 1)) { return CliExit.Refuse(verb: Verb, what: What, why: $"git config exited {read.ExitCode}: {read.Stderr.Trim()}"); }
        if (read.ExitCode == 0) {
            var value = read.Stdout.Trim();

            if (!PuckPaths.Comparer.Equals(x: Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(basePath: root, path: value)), y: hooks)) {
                return Wrong(check: check, what: What, why: $"is {value}; it was not replaced.");
            }
        } else if (check) {
            return Wrong(check: check, what: What, why: $"is not set, so the tracked hooks in {HooksPath} do not run; run puck setup.");
        } else {
            var write = await CliGit.RunAsync(arguments: ["config", "--local", What, HooksPath], cancellationToken: cancellationToken, repository: root).ConfigureAwait(continueOnCapturedContext: false);

            if (write.ExitCode != 0) { return CliExit.Refuse(verb: Verb, what: What, why: $"git config exited {write.ExitCode}: {write.Stderr.Trim()}"); }
        }
        // Git refuses every commit whose hook cannot start, naming the hook and not the interpreter it lacks. Run the hook as
        // Git runs it, over its own text: no line of it begins with the trailer it refuses.
        var run = await CliGit.RunAsync(arguments: ["hook", "run", "--ignore-missing", "commit-msg", "--", $"{HooksPath}/commit-msg"], cancellationToken: cancellationToken, repository: root).ConfigureAwait(continueOnCapturedContext: false);

        if (run.ExitCode != 0) {
            return Wrong(check: check, what: What, why: $"{HooksPath}/commit-msg cannot run, so git refuses every commit here. It needs {(OperatingSystem.IsWindows() ? "Node.js (node.exe)" : "/bin/sh and grep")} on PATH. git hook run exited {run.ExitCode}: {run.Stderr.Trim()}");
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
            using var handle = OpenDirectory(access: GenericWrite, disposition: OpenExisting, flags: BackupSemantics | OpenReparsePoint, name: link, security: 0, share: ShareAll, template: 0);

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
