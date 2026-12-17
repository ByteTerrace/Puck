using Puck.Abstractions;

namespace Puck.Cli.Analysis;

// Several suites deliberately resolve the checkout above their binaries (including for Git reads and the
// build stamp). A discovery ceiling cannot stop an explicit git -C there. Give them their own checkout, with
// neither a shared common directory, a remote back to the caller, nor hard links to any of its files.
public static class MutationCheckout {
    public static async Task CreateAsync(string root, string scratch, CancellationToken cancellationToken) {
        var environment = GitEnvironment(temporary: scratch);

        environment["GIT_CEILING_DIRECTORIES"] = Directory.GetParent(path: scratch)!.FullName;
        async Task<string> Git(string directory, string[] arguments, string? input = null) {
            var run = await ChildProcess.RunAsync(
                fileName: "git", arguments: ["-C", directory, .. arguments], input: (input ?? string.Empty),
                environment: environment, removeEnvironmentPrefix: "GIT_", timeout: CliGit.Bound, cancellationToken: cancellationToken);

            if (run.TimedOut || (run.ExitCode != 0)) { throw new IOException(message: $"mutate: git {arguments[0]} failed: {run.Stderr}"); }
            return run.Stdout;
        }

        _ = await Git(directory: scratch, arguments: ["clone", "--local", "--no-hardlinks", "--no-checkout", "--single-branch", "--no-tags", "--quiet", "--", root, "."]);
        if (!Directory.Exists(path: Path.Combine(path1: scratch, path2: ".git")) ||
            File.Exists(path: Path.Combine(path1: scratch, path2: ".git/objects/info/alternates"))) {
            throw new IOException(message: "mutate: could not obtain a private Git directory and object store.");
        }
        _ = await Git(directory: scratch, arguments: ["remote", "remove", "origin"]);
        // Reproduce staged, unstaged and untracked input, including deletions. Reading the index as entries
        // avoids transplanting a split index or any machine-local extension into the isolated copy.
        var index = await Git(directory: root, arguments: ["ls-files", "--stage", "-z"]);
        _ = await Git(directory: scratch, arguments: ["update-index", "-z", "--index-info"], input: index);
        var listed = await Git(directory: root, arguments: ["ls-files", "-z", "--cached", "--others", "--exclude-standard"]);
        var files = listed.Split(separator: '\0', options: StringSplitOptions.RemoveEmptyEntries)
            .Select(selector: file => Path.Combine(path1: root, path2: file)).Where(predicate: File.Exists);

        _ = CliFiles.CopyDirectory(source: root, destination: scratch, files: files);
    }

    internal static async Task CopySuiteAsync(string output, string directory, string suite, CancellationToken cancellationToken) {
        _ = CliFiles.CopyDirectory(destination: directory, intoEmpty: true, source: output);
        if (suite != "Puck.Cli.Agents.Tests") { return; }

        // The agents verb resolves a run store from the current directory before checking its arguments.
        // Give it an empty repository at xUnit's working directory. Keep the discovery fence in place:
        // neither a missing -C nor a genuine store lookup should reach even the snapshot's Git config.
        var initialized = await ChildProcess.RunAsync(
            fileName: "git", arguments: ["-C", directory, "init", "--quiet", "--template="], input: string.Empty,
            environment: GitEnvironment(temporary: directory), removeEnvironmentPrefix: "GIT_", timeout: CliGit.Bound, cancellationToken: cancellationToken);

        if (initialized.TimedOut || (initialized.ExitCode != 0)) {
            throw new IOException(message: $"mutate: could not initialize the suite's empty repository: {initialized.Stderr}");
        }
    }

    // Some suites start a built executable by checkout-relative path. The Operator interop suite also
    // resolves the CLI through the checkout store. Seed that private store with the same Release output
    // the suite was built against so a mutation cannot start a build or publish into the caller's store.
    internal static async Task CopyToolsAsync(string root, string scratch, string[] suites, CancellationToken cancellationToken) {
        void Copy(string project) {
            var output = $"src/{project}/bin/Release/net11.0";
            _ = CliFiles.CopyDirectory(source: Path.Combine(path1: root, path2: output), destination: Path.Combine(path1: scratch, path2: output), intoEmpty: true);
        }

        if (suites.Any(predicate: static suite => suite is "Puck.Cli.Tests" or "Puck.Cli.Worlds.Tests" or "Puck.Cli.Runs.Tests")) { Copy(project: "Puck.World"); }
        if (suites.Contains(value: "Puck.Cli.Shaders.Tests")) { Copy(project: "Puck.Shaders.Generator"); }
        if (!suites.Contains(value: "Puck.Cli.Tests")) { return; }

        var sources = await CliSources.ReadAsync(checkout: scratch, cancellationToken: cancellationToken);
        var store = sources.Store;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var bound = TimeSpan.FromMinutes(minutes: 1);
        using var claim = store.AcquireBuild(key: sources.Key, clock: watch, budget: bound, waited: out _, cancellationToken: cancellationToken)
            ?? throw new IOException(message: "mutate: could not claim the private CLI build.");
        var staging = store.CreateStaging(claim: claim);

        _ = CliFiles.CopyDirectory(source: Path.Combine(path1: root, path2: "src/Puck.Cli/bin/Release/net11.0"), destination: staging, intoEmpty: true);
        using var published = store.Publish(claim: claim, staging: staging, artifactName: CliPaths.ToolAssembly, clock: watch, budget: bound, cancellationToken: cancellationToken)
            ?? throw new IOException(message: "mutate: could not publish the private CLI build.");
    }

    internal static Dictionary<string, string?> GitEnvironment(string temporary) => new(comparer: StringComparer.OrdinalIgnoreCase) {
        ["GIT_CONFIG_NOSYSTEM"] = "1",
        ["GIT_CONFIG_SYSTEM"] = Path.Combine(path1: temporary, path2: "system.gitconfig"),
        ["GIT_CONFIG_GLOBAL"] = Path.Combine(path1: temporary, path2: "global.gitconfig"),
    };
}
