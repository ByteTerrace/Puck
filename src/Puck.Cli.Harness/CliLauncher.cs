using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Puck.Abstractions;
using Puck.Confinement;
using Puck.Hosting;

namespace Puck.Cli;

/// <summary>
/// The PATH launcher's installation (<c>puck setup --launcher</c>). The directory holds the native reader
/// (<c>build/puck.cs</c>), a <see cref="BuildArtifactStore"/> of build helpers under <see cref="CliSources.StoreName"/>,
/// and <see cref="CliSources.HelperPointer"/>, which names the current helper's key. The reader runs a cache miss with
/// the published build the lease root names (<see cref="CliSources.OpenLeaseSpeaker"/>) and falls back to the helper
/// only when none is published, so the helper is needed to bootstrap and rarely after.
/// </summary>
public static class CliLauncher {
    // The newest helper and the one before it: a refresh leaves a running launcher's helper in place.
    private const int HelperCapacity = 2;

    /// <summary>Says what a machine lacks to compile the native launcher, or <see langword="null"/> when it lacks nothing
    /// this can see: .NET Native AOT links the image with the platform's C toolchain, which on Linux is clang or gcc on
    /// PATH. Without one the SDK fails deep inside the publish with "Platform linker ('clang' or 'gcc') not found".</summary>
    /// <param name="found">Whether an executable of the given name is on PATH.</param>
    /// <returns>The refusal's reason, naming what to install, or <see langword="null"/>.</returns>
    public static string? MissingLinker(Func<string, bool> found) {
        ArgumentNullException.ThrowIfNull(argument: found);
        if (!OperatingSystem.IsLinux() || found(arg: "clang") || found(arg: "gcc")) { return null; }

        return "the launcher is compiled with .NET Native AOT, which links it with clang or gcc, and neither is on PATH. Install clang (Debian and Ubuntu: sudo apt install clang zlib1g-dev; Fedora: sudo dnf install clang zlib-devel; Arch: sudo pacman -S clang), or on a read-only system image such as SteamOS's, install it in a container and export it to PATH (distrobox create --name dev; distrobox enter dev -- sudo apt install clang zlib1g-dev; distrobox-export --bin /usr/bin/clang --export-path ~/.local/bin), then run puck setup --launcher again";
    }
    /// <summary>Installs or refreshes the launcher in <paramref name="directory"/> from <paramref name="root"/>, with a
    /// copy of the checkout's published CLI as the helper. The native image may be mapped for hours: <see cref="AtomicFile"/>
    /// moves a mapped image aside on Windows. A helper a running launcher holds stays published until it is released.</summary>
    /// <param name="root">The checkout whose <c>build/puck.cs</c> is published.</param>
    /// <param name="directory">The PATH directory.</param>
    /// <param name="cancellationToken">Cancels the lease wait and the publish.</param>
    /// <returns>The exit code.</returns>
    public static async Task<int> InstallAsync(string root, string directory, CancellationToken cancellationToken) {
        const string Verb = "setup";
        var target = Path.GetFullPath(path: directory);
        var executable = InstallLayout.ExecutableFileName(name: "puck");
        var destination = Path.Combine(path1: target, path2: executable);
        var pointer = Path.Combine(path1: target, path2: CliSources.HelperPointer);

        if (PuckPaths.IsWithin(path: target, root: AppContext.BaseDirectory) ||
            (File.Exists(path: pointer) ? !CliSources.IsKey(text: File.ReadAllText(path: pointer).Trim()) : File.Exists(path: destination))) {
            return CliExit.Refuse(verb: Verb, what: target, why: "choose a separate PATH directory without an existing command");
        }
        // The helper is the checkout's own published CLI, never the directory this command happens to run from.
        using var source = await CliResolver.ResolveAsync(cancellationToken: cancellationToken, checkout: root).ConfigureAwait(continueOnCapturedContext: false);
        using var slot = await CliLease.AcquireAsync(name: "build", ancestor: ProcessInspection.IsAncestor, checkout: root, holder: "puck setup",
            root: await CliLease.RootAsync(cancellationToken: cancellationToken, checkout: root).ConfigureAwait(continueOnCapturedContext: false),
            cancellationToken: cancellationToken, clock: TimeProvider.System, wait: CliLease.DefaultWait).ConfigureAwait(continueOnCapturedContext: false);

        if (MissingLinker(found: static name => (SourceTreeStamp.OnPath(name: name) is not null)) is { } missing) {
            return CliExit.Refuse(verb: Verb, what: "--launcher", why: missing);
        }
        using var staging = RunDirectory.Create(prefix: "puck-launcher-", keepOnFailure: false);

        // File-based apps accept SDK switches only. Directory.Build.rsp already disables node reuse.
        var publish = await CliProcess.RunAsync(fileName: "dotnet", workingDirectory: root, capture: false, cancellationToken: cancellationToken,
            arguments: ["publish", "build/puck.cs", "-c", "Release", "--output", staging.Path]).ConfigureAwait(continueOnCapturedContext: false);

        if (publish.ExitCode != 0) { return publish.ExitCode; }
        var store = new BuildArtifactStore(capacity: HelperCapacity, root: Path.Combine(path1: target, path2: CliSources.StoreName));
        var key = source.Key;
        var clock = Stopwatch.StartNew();
        var budget = TimeSpan.FromMinutes(minutes: 1);

        using (var claim = (store.AcquireBuild(budget: budget, cancellationToken: cancellationToken, clock: clock, key: key, waited: out _)
            ?? throw new TimeoutException(message: $"Timed out claiming helper {key} in {store.Root}."))) {
            var helper = store.CreateStaging(claim: claim);

            try {
                _ = CliFiles.CopyDirectory(destination: helper, intoEmpty: true, source: Path.GetDirectoryName(path: source.Path)!);
                using var published = (store.Publish(artifactName: CliSources.Entry, budget: budget, cancellationToken: cancellationToken, claim: claim, clock: clock, staging: helper)
                    ?? throw new TimeoutException(message: $"Timed out publishing helper {key} in {store.Root}."));

                AtomicFile.WriteAllText(contents: key, path: pointer);
            } finally {
                store.Discard(claim: claim, staging: helper);
            }
        }
        _ = AtomicFile.CopyIfChanged(destination: destination, source: Path.Combine(path1: staging.Path, path2: executable));
        AdmitReaders(directory: target);
        Console.Out.WriteLine(value: $"setup: installed {destination}. Put {target} first on PATH.");
        return CliExit.Success;
    }
    /// <summary>Lets every local user read and run what a directory holds, as they may the .NET host. A directory in a user's
    /// profile admits that user alone, and a sandboxed agent runs with a token that passes only where a group is admitted, so
    /// without this it cannot start <c>puck</c> at all. Elsewhere than Windows nothing changes.</summary>
    /// <param name="directory">The launcher's directory.</param>
    public static void AdmitReaders(string directory) {
        if (!OperatingSystem.IsWindows()) { return; }
        var info = new DirectoryInfo(path: directory);
        var security = info.GetAccessControl(includeSections: AccessControlSections.Access);
        var users = new SecurityIdentifier(domainSid: null, sidType: WellKnownSidType.BuiltinUsersSid);
        // Shares can inherit separate effective and inherit-only rules in an order .NET refuses to edit.
        // Leave a directory that already admits readers (including on newly installed files) alone.
        const FileSystemRights GenericReadExecute = unchecked((FileSystemRights)0xA0000000);
        var here = false;
        var below = false;

        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier))) {
            if ((rule.IdentityReference != users) || (rule.AccessControlType != AccessControlType.Allow)) { continue; }
            var readable = (rule.FileSystemRights.HasFlag(flag: FileSystemRights.ReadAndExecute) || rule.FileSystemRights.HasFlag(flag: GenericReadExecute));

            here |= (readable && !rule.PropagationFlags.HasFlag(flag: PropagationFlags.InheritOnly));
            below |= (readable && rule.InheritanceFlags.HasFlag(flag: InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit) && !rule.PropagationFlags.HasFlag(flag: PropagationFlags.NoPropagateInherit));
        }
        if (here && below) { return; }

        security.AddAccessRule(rule: new FileSystemAccessRule(
            fileSystemRights: FileSystemRights.ReadAndExecute,
            identity: users,
            inheritanceFlags: InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            propagationFlags: PropagationFlags.None,
            type: AccessControlType.Allow
        ));
        info.SetAccessControl(directorySecurity: security);
    }
}
