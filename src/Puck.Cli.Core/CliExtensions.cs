using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Puck.Abstractions;
using Puck.Hosting;

namespace Puck.Cli;

/// <summary>
/// The CLI process's installed extensions, shared by its verbs and nested invocations. Nothing composes them until a
/// verb reads them (an extension's own verb, or a <c>--host</c> or <c>--provider</c> selection), so an installation no
/// verb reads can never break one. The CLI searches <c>extensions</c> under the working directory, then under the
/// checkout holding it, then beside the CLI itself, and refuses an installation built against other sources than this
/// CLI before it loads anything from it.
/// </summary>
/// <remarks>The CLI's search order and staleness refusal are its own: every other host keeps
/// <see cref="PuckExtensionDiscovery.DefaultDirectories"/> and composes what it finds.</remarks>
public static class CliExtensions {
    /// <summary>The directory an extension installs under, as <c>&lt;directory&gt;/&lt;name&gt;/&lt;name&gt;.dll</c>.</summary>
    public const string DirectoryName = "extensions";

    private static readonly Lock Gate = new();
    private static PuckExtensionSet? Extensions;

    static CliExtensions() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Extensions?.DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>Gets the immutable installation for this process, composed on first read; registration performs no
    /// provider I/O.</summary>
    /// <exception cref="PuckExtensionException">An installation is stale (<see cref="StaleAssembly"/>) or cannot be
    /// installed (<see cref="PuckExtensionDiscovery.Compose"/>). Nothing is kept, so the next read refuses again.</exception>
    public static PuckExtensionSet Installed {
        get {
            lock (Gate) {
                return Extensions ??= Discover(
                    hostDirectory: AppContext.BaseDirectory,
                    workingDirectory: Environment.CurrentDirectory
                );
            }
        }
    }

    /// <summary>Installs an explicitly composed set before the process's first verb, for an embedding host or a test.
    /// The CLI owns the supplied set after success and disposes it at process exit.</summary>
    public static void Install(PuckExtensionSet extensions) {
        ArgumentNullException.ThrowIfNull(argument: extensions);

        lock (Gate) {
            if (Extensions is not null) { throw new InvalidOperationException(message: "The CLI's extensions are already installed."); }
            Extensions = extensions;
        }
    }
    /// <summary>Gets the directories the CLI searches, in order: <c>extensions</c> under
    /// <paramref name="workingDirectory"/>, under the checkout holding it, and under <paramref name="hostDirectory"/>,
    /// each once.</summary>
    /// <param name="workingDirectory">The directory the CLI runs in.</param>
    /// <param name="hostDirectory">The directory the CLI's assemblies sit in.</param>
    /// <returns>The distinct full paths, whether or not they exist.</returns>
    public static IReadOnlyList<string> SearchDirectories(string workingDirectory, string hostDirectory) {
        var working = Path.GetFullPath(path: workingDirectory);
        string[] candidates = [
            Path.Combine(path1: working, path2: DirectoryName),
            .. ((RepositoryPaths.FindRootAbove(start: working) is { } checkout) ? [Path.Combine(path1: checkout, path2: DirectoryName)] : Array.Empty<string>()),
            Path.Combine(path1: hostDirectory, path2: DirectoryName),
        ];

        return [.. candidates
            .Select(selector: static directory => Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: directory)))
            .Distinct(comparer: PuckPaths.Comparer)];
    }
    /// <summary>Composes every extension installed in the CLI's search directories, after refusing any installation
    /// built against other sources than the CLI in <paramref name="hostDirectory"/>.</summary>
    /// <param name="workingDirectory">The directory the CLI runs in.</param>
    /// <param name="hostDirectory">The directory the CLI's assemblies sit in.</param>
    /// <returns>The composed set.</returns>
    /// <exception cref="PuckExtensionException">An installation is stale, or discovery refuses one.</exception>
    [UnconditionalSuppressMessage(category: "Trimming", checkId: "IL2026", Justification = "The CLI loads installed extensions from disk by design; it is not trimmed.")]
    public static PuckExtensionSet Discover(string workingDirectory, string hostDirectory) {
        var directories = SearchDirectories(
            hostDirectory: hostDirectory,
            workingDirectory: workingDirectory
        );

        foreach (var directory in directories.Where(predicate: Directory.Exists)) {
            foreach (var installation in Directory.EnumerateDirectories(path: directory).Order(comparer: StringComparer.Ordinal)) {
                if (StaleAssembly(hostDirectory: hostDirectory, installation: installation) is { } differs) {
                    var name = Path.GetFileName(path: installation);

                    throw new PuckExtensionException(message: $"The {name} extension at '{PuckPaths.Slashed(path: installation)}' was built against other sources than this CLI ({differs} differs); reinstall it: {InstallCommand(extension: name, workingDirectory: workingDirectory)}");
                }
            }
        }
        return PuckExtensionDiscovery.Compose(
            builtIns: [],
            directories: directories
        );
    }
    /// <summary>Names the first assembly an installation carries a private copy of that differs from the CLI's own: an
    /// installation holds the <c>Puck.*</c> assemblies it was compiled against, and a deterministic build of the same
    /// sources gives each the same module version id, so a different one means the extension was built from other
    /// sources than this CLI and would run against contracts it was not compiled for.</summary>
    /// <param name="installation">The extension's install directory, <c>extensions/&lt;name&gt;</c>.</param>
    /// <param name="hostDirectory">The directory the CLI's assemblies sit in.</param>
    /// <returns>The differing assembly's file name, or <see langword="null"/> when every shared copy matches.</returns>
    public static string? StaleAssembly(string installation, string hostDirectory) {
        var primary = (Path.GetFileName(path: Path.TrimEndingDirectorySeparator(path: installation)) + ".dll");

        foreach (var copy in Directory.EnumerateFiles(path: installation, searchPattern: "Puck.*.dll").Order(comparer: StringComparer.Ordinal)) {
            var file = Path.GetFileName(path: copy);
            var own = Path.Combine(path1: hostDirectory, path2: file);

            if (string.Equals(a: file, b: primary, comparisonType: StringComparison.OrdinalIgnoreCase) || !File.Exists(path: own)) { continue; }
            // A file that carries no managed metadata (a native library under a Puck name) has no version to compare.
            if ((ModuleVersion(path: copy) is { } theirs) && (ModuleVersion(path: own) is { } ours) && (theirs != ours)) { return file; }
        }
        return null;
    }
    /// <summary>Creates an installed extension's verb, composing the installation if nothing has yet.</summary>
    /// <param name="name">The verb's name, the key its extension registers a <see cref="CliExtensionVerb"/> under.</param>
    /// <param name="extension">The extension that provides it, which the refusal names.</param>
    /// <param name="clock">The CLI host's clock.</param>
    /// <param name="command">The verb; meaningful only when this returns <see langword="true"/>.</param>
    /// <param name="reason">Why the verb is unavailable: the installation's refusal, or that no installed extension
    /// provides it, with the command that installs it.</param>
    /// <returns>Whether the verb was created.</returns>
    public static bool TryCreateVerb(string name, string extension, TimeProvider clock, [NotNullWhen(returnValue: true)] out Command? command, out string reason) {
        command = null;
        try {
            if (Installed.TryGet<CliExtensionVerb>(contribution: out var verb, key: name)) {
                command = verb.Create(clock: clock);
                reason = string.Empty;
                return true;
            }
        } catch (PuckExtensionException refusal) {
            reason = refusal.Message;
            return false;
        }
        reason = $"the {extension} extension is not installed (searched {string.Join(separator: ", ", values: SearchDirectories(hostDirectory: AppContext.BaseDirectory, workingDirectory: Environment.CurrentDirectory).Select(selector: static directory => $"'{PuckPaths.Slashed(path: directory)}'"))}); install it: {InstallCommand(extension: extension, workingDirectory: Environment.CurrentDirectory)}";
        return false;
    }
    /// <summary>The command that installs an extension from the checkout holding <paramref name="workingDirectory"/>,
    /// where the CLI finds it from anywhere in that checkout.</summary>
    /// <param name="extension">The extension's project and assembly name.</param>
    /// <param name="workingDirectory">The directory the CLI runs in.</param>
    /// <returns>The <c>dotnet publish</c> command line.</returns>
    public static string InstallCommand(string extension, string workingDirectory) {
        var checkout = RepositoryPaths.FindRootAbove(start: Path.GetFullPath(path: workingDirectory));
        var output = ((checkout is null)
            ? $"{DirectoryName}/{extension}"
            : PuckPaths.Slashed(path: Path.Combine(path1: checkout, path2: DirectoryName, path3: extension)));

        return $"dotnet publish src/{extension} -c Release -o {output}{((checkout is null) ? " (from a Puck checkout)" : string.Empty)}";
    }

    private static Guid? ModuleVersion(string path) {
        using var stream = File.OpenRead(path: path);
        using var reader = new PEReader(peStream: stream);

        try {
            if (!reader.HasMetadata) { return null; }
            var metadata = reader.GetMetadataReader();

            return metadata.GetGuid(handle: metadata.GetModuleDefinition().Mvid);
        } catch (BadImageFormatException) {
            return null;
        }
    }
}
