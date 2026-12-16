using System.CommandLine;

namespace Puck.Cli.NuGet;

/// <summary>
/// The GitHub side of a NuGet publication: the ref gate, the version tag, the release record, and the check that the
/// published CLI installs. <c>gh</c> and <c>git</c> supply authentication; GITHUB_SHA,
/// GITHUB_REF, GITHUB_REPOSITORY, GITHUB_RUN_ID, and GITHUB_RUN_ATTEMPT come from the workflow.
/// </summary>
internal static class NuGetReleaseCommand {
    // nuget.org indexes a push minutes after it accepts it, so the install check waits the index out rather than failing.
    private const int InstallAttempts = 30;

    private static async Task<int> GateAsync() {
        var root = RepositoryPaths.RequireRoot();
        var tag = Version(root: root);
        var reference = CliGitHub.Ref;
        var commit = CliGitHub.Sha;

        if (
            (reference != "refs/heads/main") &&
            (reference != ("refs/tags/" + tag))
        ) {
            throw new InvalidOperationException(message: "Release from main, or from the existing version tag for retries and additional batches.");
        }
        await GitAsync(
            root,
            "merge-base",
            "--is-ancestor",
            commit,
            "origin/main"
        );
        if (
            (await TagCommitAsync(
            root: root,
            tag: tag
        ) is { } bound) &&
            (bound != commit)
        ) {
            throw new InvalidOperationException(message: $"{tag} is already bound to another commit. Run from {tag} or bump the shared version.");
        }
        return 0;
    }
    private static async Task<string> GitAsync(string root, params string[] arguments) => (await CliProcess.RunCheckedAsync(
        arguments: arguments,
        capture: true,
        fileName: "git",
        workingDirectory: root
    )).Trim();
    private static Task<string> RunInstallAsync(string file, IEnumerable<string> arguments) => CliProcess.RunCheckedAsync(
        fileName: file, arguments: arguments, capture: true, workingDirectory: RepositoryPaths.RequireRoot());
    private static async Task<int> VerifyInstallAsync(string version) {
        var root = RepositoryPaths.RequireRoot();
        // Install attempts retry while the publication propagates, so a failed one is not evidence worth keeping.
        using var run = RunDirectory.Create(
            keepOnFailure: false,
            prefix: "puck-official-install-"
        );
        var directory = run.Path;

        // The published package is proven in an empty tool path before tracked configuration changes.
        var executable = await CandidateCliInstall.InstallAsync(
            configFile: Path.Combine(
                path1: root,
                path2: "nuget.config"
            ),
            tool: Path.Combine(path1: directory, path2: "tool"),
            run: RunInstallAsync,
            version: NuGetCommand.ValidateVersion(version: version)
        );

        await CliProcess.RunCheckedAsync(
            arguments: ["nuget", "--help"],
            fileName: executable,
            workingDirectory: root
        );
        return 0;
    }
    private static async Task<int> VerifyPublishedAsync(string packages) {
        var root = RepositoryPaths.RequireRoot();
        var version = NuGetCommand.ReadVersion(root: root);

        if (!File.Exists(path: Path.Combine(
            path1: packages,
            path2: $"ByteTerrace.Puck.Cli.{version}.nupkg"
        ))) {
            Console.WriteLine(value: "The batch does not publish the CLI; nothing to verify.");
            return 0;
        }
        await Puck.Abstractions.Retry.RetryAsync(
            action: () => VerifyInstallAsync(version: version),
            attempts: InstallAttempts,
            delay: TimeSpan.FromSeconds(seconds: 10),
            report: static (error, attempt) => $"Publication is not installable yet ({error.Message}); attempt {attempt}/{InstallAttempts}."
        );
        return 0;
    }
    private static async Task<int> ReleaseAsync(string manifest) {
        var root = RepositoryPaths.RequireRoot();
        var tag = Version(root: root);
        var existing = await CliProcess.RunAsync(
            arguments: ["release", "view", tag, "--json", "tagName"],
            fileName: "gh",
            workingDirectory: root
        );

        if (
            (existing.ExitCode != 0) &&
            !existing.Stderr.Contains(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            value: "not found"
        )
        ) {
            throw new InvalidOperationException(message: $"gh release view {tag} failed: {existing.Stderr.Trim()}");
        }
        if (existing.ExitCode != 0) {
            string[] prerelease = (tag.Contains(value: '-')
                ? ["--prerelease"]
                : []
            );

            await CliProcess.RunCheckedAsync(
                arguments: ["release", "create", tag, "--verify-tag", "--title", tag, "--generate-notes", .. prerelease],
                fileName: "gh",
                workingDirectory: root
            );
        }
        // An existing release receives each additional batch as its own manifest asset, named by its run, staged in a run
        // directory of its own rather than the working directory.
        using var staging = RunDirectory.Create(keepOnFailure: false, prefix: "puck-nuget-release-");
        var copy = Path.Combine(path1: staging.Path, path2: $"release-{CliGitHub.RunId}-{CliGitHub.RunAttempt}.json");

        File.Copy(
            destFileName: copy,
            overwrite: false,
            sourceFileName: Path.GetFullPath(path: manifest)
        );
        await CliProcess.RunCheckedAsync(
            arguments: ["release", "upload", tag, copy],
            fileName: "gh",
            workingDirectory: root
        );
        return 0;
    }
    private static async Task<int> SmokeAsync(string packages) {
        var root = RepositoryPaths.RequireRoot();
        using var run = RunDirectory.Create(prefix: "puck-package-smoke-");
        var directory = run.Path;

        CliScratchDirectories.PinSdk(directory: directory);

        var executable = await CandidateCliInstall.CandidateAsync(feed: packages, tool: Path.Combine(path1: directory, path2: "tool"), directory: directory, run: RunInstallAsync);
        var project = Path.Combine(
            path1: root,
            path2: "src/Puck.Cli/Puck.Cli.csproj"
        );

        await CliProcess.RunCheckedAsync(
            arguments: ["nuget", "--help"],
            fileName: executable,
            workingDirectory: root
        );
        await CliProcess.RunCheckedAsync(
            arguments: ["search", "PackAsTool", project, "-M", "0"],
            fileName: executable,
            workingDirectory: root
        );
        await CliProcess.RunCheckedAsync(
            arguments: ["declarations", Path.Combine(
                    path1: root,
                    path2: "src/Puck.Cli.Release/NuGet/NuGetCommand.cs"
                ), "--members"],
            fileName: executable,
            workingDirectory: root
        );
        // Workspace build-host packaging is exercised against a tiny standalone project.
        var probe = Path.Combine(
            path1: directory,
            path2: "probe"
        );

        Directory.CreateDirectory(path: probe);
        File.WriteAllText(
            contents: "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>",
            path: Path.Combine(
                path1: probe,
                path2: "Probe.csproj"
            )
        );
        File.WriteAllText(
            contents: "public sealed class Probe { public int Value() => 1; public int Read() => Value(); }",
            path: Path.Combine(
                path1: probe,
                path2: "Probe.cs"
            )
        );
        await CliProcess.RunCheckedAsync(
            arguments: ["restore", CliOptions.NoNodeReuse, Path.Combine(
                    path1: probe,
                    path2: "Probe.csproj"
                ), "--disable-build-servers", "--configfile", Path.Combine(
                    path1: root,
                    path2: "nuget.config"
                )],
            fileName: "dotnet",
            workingDirectory: root
        );
        await CliProcess.RunCheckedAsync(
            arguments: ["build", CliOptions.NoNodeReuse, Path.Combine(
                    path1: probe,
                    path2: "Probe.csproj"
                ), "--disable-build-servers", "-c", "Release", "--no-restore"],
            fileName: "dotnet",
            workingDirectory: root
        );
        var references = await CliProcess.RunCheckedAsync(
            arguments: ["references", "Value", "--project", Path.Combine(
                    path1: probe,
                    path2: "Probe.csproj"
                )],
            capture: true,
            fileName: executable,
            workingDirectory: root
        );

        if (!references.Contains(
            comparisonType: StringComparison.Ordinal,
            value: "Probe.cs"
        )) { throw new InvalidDataException(message: "The packaged Roslyn workspace host did not resolve the probe."); }
        run.Conclude(passed: true);
        return 0;
    }
    private static async Task<int> TagAsync() {
        var root = RepositoryPaths.RequireRoot();
        var tag = Version(root: root);
        var commit = CliGitHub.Sha;

        if (await TagCommitAsync(
            root: root,
            tag: tag
        ) is { } bound) {
            if (bound != commit) { throw new InvalidOperationException(message: $"{tag} is bound to {bound}, not this commit."); }
            return 0;
        }
        await CliProcess.RunCheckedAsync(
            arguments: ["api", "--method", "POST", $"repos/{CliGitHub.Repository}/git/refs", "--raw-field", ("ref=refs/tags/" + tag), "--raw-field", ("sha=" + commit)],
            fileName: "gh",
            workingDirectory: root
        );
        return 0;
    }
    private static async Task<string?> TagCommitAsync(string root, string tag) {
        var listed = await GitAsync(
            root,
            "tag",
            "--list",
            tag
        );

        return ((listed.Length == 0)
            ? null
            : await GitAsync(
                root,
                "rev-parse",
                (tag + "^{commit}")
            )
        );
    }
    private static string Version(string root) => ("v" + NuGetCommand.ReadVersion(root: root));

    public static Command Gate() {
        var command = new Command(
            description: "Refuse a release from any ref other than main or the shared version's own tag, or from a commit outside main's history, or at a version tag bound to another commit.",
            name: "gate"
        );

        command.SetAction(action: (_, _) => GateAsync());
        return command;
    }

    private static Command CreateSingleArgumentCommand(
        Func<string, Task<int>> action,
        string argumentDescription,
        string argumentName,
        string commandDescription,
        string commandName
    ) {
        var argument = new Argument<string>(name: argumentName) { Description = argumentDescription };
        var command = new Command(
            description: commandDescription,
            name: commandName
        ) { argument };

        command.SetAction(action: (parseResult, _) => action(parseResult.GetRequiredValue(argument: argument)));
        return command;
    }

    public static Command VerifyPublished() =>
        CreateSingleArgumentCommand(
            action: static packages => VerifyPublishedAsync(packages: packages),
            argumentDescription: "The pushed batch directory; the check runs only when it holds the CLI package.",
            argumentName: "packages",
            commandDescription: "Wait for the just-published CLI to become installable, install it in isolation and run it.",
            commandName: "verify-published"
        );
    public static Command Release() =>
        CreateSingleArgumentCommand(
            action: static manifest => ReleaseAsync(manifest: manifest),
            argumentDescription: "The batch's release.json.",
            argumentName: "manifest",
            commandDescription: "Create the GitHub Release for v<version> when missing, then upload the batch manifest named for the run and attempt.",
            commandName: "release"
        );
    public static Command Smoke() =>
        CreateSingleArgumentCommand(
            action: static packages => SmokeAsync(packages: packages),
            argumentDescription: "The directory holding the packed CLI.",
            argumentName: "packages",
            commandDescription: "Install the packed CLI into a temporary tool path from an exclusive feed and exercise its verbs, including the Roslyn workspace host over a probe project.",
            commandName: "smoke"
        );
    public static Command Tag() {
        var command = new Command(
            description: "Bind v<version> to GITHUB_SHA, or verify the existing tag already binds it.",
            name: "tag"
        );

        command.SetAction(action: (_, _) => TagAsync());
        return command;
    }
}
