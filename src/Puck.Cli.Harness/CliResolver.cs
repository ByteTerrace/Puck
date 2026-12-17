using System.Diagnostics;
using Puck.Hosting;

namespace Puck.Cli;

/// <summary>A locked restore prevented the CLI from building. Only an explicit locks request can repair it.</summary>
public sealed class CliLockedRestoreException(string message) : InvalidOperationException(message);

/// <summary>The checkout's sources do not build a CLI, or changed while one built. Building the same sources again
/// fails the same way, so a caller that retries keys its retries by the sources.</summary>
public sealed class CliBuildFailedException(string? key, string message) : IOException(message) {
    /// <summary>The source key whose build failed, or null when the sources changed during the build.</summary>
    public string? Key { get; } = key;

    /// <summary>Whether an earlier build of the same sources recorded this failure, so none ran now.</summary>
    public bool Recorded { get; init; }

    /// <summary>The first error line the failure quotes, or its first line.</summary>
    public string FirstError => Message.Split(separator: '\n').Select(selector: static line => line.Trim())
        .FirstOrDefault(predicate: static line => line.Contains(value: ": error ", comparisonType: StringComparison.Ordinal)) ?? Message.Split(separator: '\n')[0].Trim();
}

/// <summary>The checkout build both the installed tool and a persistent Operator front follow.</summary>
public static class CliResolver {
    private const string StoreName = CliSources.StoreName;

    // An agent supervisor or MCP worker can outlive its launcher. Keep this copy pinned independently
    // for the process lifetime, including when the working directory belongs to a different worktree.
    public static BuildArtifact? PinRunningBuild() => PinRunningBuild(isHelper: out _);

    /// <summary>Pins the running store build for the process lifetime and reports whether it lives in a launcher's
    /// installed helper store rather than a checkout's <c>puck-cli</c> store.</summary>
    public static BuildArtifact? PinRunningBuild(out bool isHelper) {
        isHelper = false;
        var directory = new DirectoryInfo(path: AppContext.BaseDirectory);

        if ((directory.Parent is not { Name: StoreName } root) || !directory.Name.Contains(value: ".build-", comparisonType: StringComparison.Ordinal)) { return null; }
        var held = new BuildArtifactStore(root: root.FullName).OpenPublished(artifactName: Path.GetFileName(path: CliPaths.Tool), key: BuildArtifactStore.KeyOf(name: directory.Name));

        if ((held is not null) && CliPaths.Same(left: held.Path, right: CliPaths.Tool)) {
            isHelper = (root.Parent is { } container) && File.Exists(path: Path.Combine(path1: container.FullName, path2: CliSources.HelperPointer));
            return held;
        }
        held?.Dispose();
        throw new IOException(message: $"The CLI build at {directory.FullName} is no longer published. Run puck again.");
    }

    /// <summary>Says how to replace a build helper older than the lease root. The launcher prefers the published build the
    /// root's record names, so this is reached only when no published build speaks the recorded protocol.</summary>
    public static string HelperRefusal(LeaseProtocolException error) {
        var directory = Path.GetDirectoryName(path: Path.GetDirectoryName(path: Path.TrimEndingDirectorySeparator(path: AppContext.BaseDirectory)));
        var launcher = ((directory is not null) && File.Exists(path: Path.Combine(path1: directory, path2: CliSources.HelperPointer))) ? $"\"{directory}\"" : "<the launcher's directory>";

        return $"puck: this checkout's CLI must be built, but the build helper speaks lease protocol {error.Spoken} and the shared lease directory records {error.Recorded}, " +
            $"and no published CLI speaking it remains. {CliLease.ProtocolAdvice(root: error.Root, recorded: error.Recorded)} Refresh the helper from a checkout at that protocol or later: dotnet run --project src/Puck.Cli.Tools -c Release -- setup --launcher {launcher}. " +
            "Checkouts whose CLI is already published keep running it.";
    }

    public static async Task<BuildArtifact> ResolveAsync(string checkout, CancellationToken cancellationToken = default) =>
        await ResolveAsync(cancellationToken: cancellationToken, sources: await CliSources.ReadAsync(checkout: checkout, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false)).ConfigureAwait(continueOnCapturedContext: false);

    /// <summary>Opens the published build of the sources, building it on a miss.</summary>
    /// <exception cref="CliBuildFailedException">The sources do not build.</exception>
    public static async Task<BuildArtifact> ResolveAsync(CliSources sources, CancellationToken cancellationToken) {
        var store = sources.Store;

        if (store.OpenPublished(artifactName: sources.Artifact, key: sources.Key) is { } hit) { return hit; }
        ThrowIfRecordedFailure(sources: sources, store: store);

        try {
            return await PublishAsync(sources: sources, store: store, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        } catch (LeaseProtocolException) when (sources.OpenLeaseSpeaker() is { } speaker) {
            // A long-lived process (an MCP front) can outlive a lease protocol raise. The published CLI the lease record
            // names speaks it: let it publish the build, as the PATH launcher would.
            using (speaker) {
                if (CliPaths.Same(left: speaker.Path, right: CliPaths.Tool)) { throw; }
                var built = await Puck.Abstractions.ChildProcess.RunAsync(arguments: [speaker.Path, "--populate-cli", sources.Engine ? "engine" : "tools"], cancellationToken: cancellationToken,
                    fileName: "dotnet", workingDirectory: sources.Checkout).ConfigureAwait(continueOnCapturedContext: false);

                if (store.OpenPublished(artifactName: sources.Artifact, key: sources.Key) is { } ready) { return ready; }
                ThrowIfRecordedFailure(sources: sources, store: store);
                var detail = built.Stderr.Trim();

                if ((built.ExitCode == 0) ||
                    detail.Contains(value: "CLI inputs changed while waiting or building", comparisonType: StringComparison.Ordinal) ||
                    ((await CliSources.ReadAsync(checkout: sources.Checkout, cancellationToken: cancellationToken, engine: sources.Engine).ConfigureAwait(continueOnCapturedContext: false)) != sources)) {
                    throw new CliBuildFailedException(key: null, message: "CLI inputs changed while waiting or building. Run puck again.");
                }
                if (detail.Contains(value: "NU1004", comparisonType: StringComparison.Ordinal)) {
                    throw new CliLockedRestoreException(message: detail);
                }
                if (detail.Contains(value: "does not build its CLI", comparisonType: StringComparison.Ordinal) ||
                    detail.Contains(value: "no source revision stamp", comparisonType: StringComparison.Ordinal)) {
                    throw new CliBuildFailedException(key: sources.Key, message: detail);
                }
                throw new IOException(message: $"The CLI at {speaker.Path}, which speaks the shared lease protocol, could not build {sources.Key}: {detail}");
            }
        } catch (Exception error) when ((error is not CliBuildFailedException) && (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)) {
            throw new IOException(message: $"No cached CLI for {sources.Key}. Run '{(sources.Engine ? "puck generate --check" : "puck --version")}' in {sources.Checkout} from a writable session to populate it. {error.Message}", innerException: error);
        }
    }

    /// <summary>Opens the sources' build as <see cref="ResolveAsync(CliSources, CancellationToken)"/> does and remembers
    /// it as the worktree's last. While the sources do not build, opens that last build instead, so an edit in progress
    /// never takes a command or a session away.</summary>
    /// <param name="sources">The worktree's sources.</param>
    /// <param name="stale">Told why the last build is served and which it is, or <see langword="null"/> for a caller
    /// that already serves a build and wants the failure.</param>
    /// <param name="cancellationToken">Cancels the build and its waits.</param>
    /// <param name="resolve">Replaces the resolver of a miss, or <see langword="null"/>.</param>
    /// <returns>The held build.</returns>
    /// <exception cref="CliBuildFailedException">The sources do not build and no last build remains.</exception>
    public static async Task<BuildArtifact> ResolveOrLastAsync(CliSources sources, Action<CliBuildFailedException, BuildArtifact>? stale, CancellationToken cancellationToken, Func<CliSources, CancellationToken, Task<BuildArtifact>>? resolve = null) {
        try {
            var build = (sources.Store.OpenPublished(artifactName: sources.Artifact, key: sources.Key)
                ?? await (resolve ?? ResolveAsync)(sources, cancellationToken).ConfigureAwait(continueOnCapturedContext: false));

            sources.RememberBuild(key: build.Key);
            return build;
        } catch (CliBuildFailedException error) when ((stale is not null) && (error.Key is not null) && (sources.OpenLastBuild() is { } last)) {
            stale(error, last);
            return last;
        }
    }

    // Sources whose build blamed their own files fail the same way again: say so without the lease or a build.
    private static void ThrowIfRecordedFailure(CliSources sources, BuildArtifactStore store) {
        if (store.Failure(key: sources.Key) is { } recorded) {
            throw new CliBuildFailedException(key: sources.Key, message: $"{sources.Checkout} does not build its CLI (recorded for these sources): {recorded}") { Recorded = true };
        }
    }

    private static async Task<BuildArtifact> PublishAsync(CliSources sources, BuildArtifactStore store, CancellationToken cancellationToken) {
        var checkout = sources.Checkout;
        var key = sources.Key;
        var clock = Stopwatch.StartNew();
        var wait = CliLease.DefaultWait;

        // Acquire the machine build slot before the claim. A holder can itself invoke puck, so a queued
        // invocation must never hold a lock that holder needs. Recheck after waiting, including the sources.
        using var slot = await CliLease.AcquireAsync(
            ancestor: ProcessInspection.IsAncestor, cancellationToken: cancellationToken, checkout: checkout, clock: TimeProvider.System,
            holder: $"puck CLI {key}", lane: CliLease.LaneOf(checkout: checkout), name: "build",
            root: sources.LeaseRoot, wait: wait
        ).ConfigureAwait(continueOnCapturedContext: false);
        using var claim = store.AcquireBuild(key: key, clock: clock, budget: wait, waited: out _, cancellationToken: cancellationToken)
            ?? throw new TimeoutException(message: $"Timed out waiting for CLI build {key}.");

        async Task CheckSourcesAsync() {
            if ((await CliSources.ReadAsync(checkout: checkout, cancellationToken: cancellationToken, engine: sources.Engine).ConfigureAwait(continueOnCapturedContext: false)) != sources) {
                throw new CliBuildFailedException(key: null, message: "CLI inputs changed while waiting or building. Run puck again.");
            }
        }
        await CheckSourcesAsync().ConfigureAwait(continueOnCapturedContext: false);
        if (store.OpenPublished(artifactName: sources.Artifact, key: key) is { } ready) { return ready; }
        // Every call in a broken worktree queues for the lease. Only the first builds.
        ThrowIfRecordedFailure(sources: sources, store: store);

        var staging = store.CreateStaging(claim: claim);

        try {
            Console.Error.WriteLine(value: $"puck: building {sources.ProjectFile} for {key}.");
            if (!CliProjectBuild.TryBuild(
                artifactName: sources.Artifact, build: out var build, cancellationToken: cancellationToken, error: out var error,
                logDirectory: Path.Combine(path1: checkout, path2: "obj"), nodes: Math.Clamp(value: Environment.ProcessorCount / 2, min: 2, max: 8),
                outputDirectory: staging, project: sources.ProjectFile, publish: true, repositoryRoot: checkout,
                properties: ["-p:CreateHardLinksForPublishFilesIfPossible=false"], timeout: TimeSpan.FromMinutes(minutes: 30))) {
                if ((build is not null) && (build.Stdout.Contains(value: "error NU1004", comparisonType: StringComparison.Ordinal) ||
                    build.Stderr.Contains(value: "error NU1004", comparisonType: StringComparison.Ordinal))) {
                    throw new CliLockedRestoreException(message: $"The CLI's locked restore failed. Run 'puck locks' in {checkout} and retry. {error}");
                }
                if ((build is not null) && CliProjectBuild.BlamesSources(build: build, repositoryRoot: checkout)) {
                    // A file edited mid-build is no verdict on the sources it now holds.
                    await CheckSourcesAsync().ConfigureAwait(continueOnCapturedContext: false);
                    try {
                        store.RecordFailure(claim: claim, reason: error);
                    } catch (Exception unrecorded) when (unrecorded is IOException or UnauthorizedAccessException) {
                        // The record saves a later call a build; the failure itself is what this call reports.
                    }
                }
                throw new CliBuildFailedException(key: key, message: $"{checkout} does not build its CLI: {error}");
            }
            if (!BuildStamp.OfExecutable(entryAssembly: Path.Combine(path1: staging, path2: sources.Artifact)).Known) {
                throw new CliBuildFailedException(key: key, message: "The CLI publish has no source revision stamp.");
            }
            await CheckSourcesAsync().ConfigureAwait(continueOnCapturedContext: false);
            return store.Publish(claim: claim, staging: staging, artifactName: sources.Artifact, clock: Stopwatch.StartNew(), budget: wait, cancellationToken: cancellationToken)
                ?? throw new TimeoutException(message: $"Timed out publishing CLI build {key}.");
        } finally {
            store.Discard(claim: claim, staging: staging);
        }
    }
}
