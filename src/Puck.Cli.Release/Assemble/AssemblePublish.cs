namespace Puck.Cli.Assemble;

/// <summary>The projects an assembled folder carries, each published by one <c>dotnet publish</c>: an engine or the CLI
/// self-contained, the launcher (the stub and the installer, Puck.Launcher.Setup), and world extensions. A subcommand
/// publishes them inside its <see cref="AssembleLease"/> hold, and each publish takes the checkout's build lock through
/// <see cref="CliProcess"/>.</summary>
public static class AssemblePublish {
    /// <summary>The longest one publish may run.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(minutes: 45);
    /// <summary>The directory of an assembled folder the launcher is published into.</summary>
    public const string LauncherDirectoryName = Puck.Launcher.Release.PlayerBuildLayout.LauncherDirectoryName;

    /// <summary>Publishes one project self-contained for this machine's runtime into <paramref name="output"/>, with its
    /// documentation and symbols left out unless <paramref name="properties"/> says otherwise.</summary>
    /// <param name="repository">The checkout.</param>
    /// <param name="project">The project file, relative to the checkout.</param>
    /// <param name="output">The directory that receives the publish.</param>
    /// <param name="properties">The MSBuild properties beyond the self-contained switch, as <c>-p:Name=Value</c>.</param>
    /// <param name="cancellationToken">Ends the publish.</param>
    /// <returns>A task that completes when the publish succeeded.</returns>
    /// <exception cref="InvalidOperationException">The publish failed.</exception>
    public static Task ProjectAsync(string repository, string project, string output, IReadOnlyList<string> properties, CancellationToken cancellationToken) => CliProcess.RunCheckedAsync(
        arguments: [.. CliProjectBuild.Arguments(project: Path.Combine(path1: repository, path2: project), publish: true), "-p:PuckSelfContained=true", .. properties, "-o", output],
        cancellationToken: cancellationToken,
        fileName: "dotnet",
        timeout: Timeout,
        workingDirectory: repository
    );
    /// <summary>Publishes the launcher a folder carries in <c>launcher/</c>: the installer (Puck.Launcher.Setup) and the
    /// stub, each as one self-contained file, since the machine that runs the folder has no .NET.</summary>
    /// <param name="repository">The checkout.</param>
    /// <param name="output">The assembled folder.</param>
    /// <param name="verb">The verb narrating the publish.</param>
    /// <param name="cancellationToken">Ends the publish.</param>
    /// <returns>A task that completes when both are published.</returns>
    public static async Task LauncherAsync(string repository, string output, string verb, CancellationToken cancellationToken) {
        // The installer first: it references the stub, so the stub publish that follows writes the stub file last.
        foreach (var project in new[] { "src/Puck.Launcher.Setup/Puck.Launcher.Setup.csproj", "src/Puck.Launcher.Stub/Puck.Launcher.Stub.csproj" }) {
            Console.WriteLine(value: $"{verb}: publishing {Path.GetFileNameWithoutExtension(path: project)} self-contained into {LauncherDirectoryName}/.");
            await ProjectAsync(
                cancellationToken: cancellationToken,
                output: Path.Combine(path1: output, path2: LauncherDirectoryName),
                project: project,
                properties: ["-p:DebugType=none", "-p:PublishDocumentationFile=false", "-p:PublishReferencesDocumentationFiles=false"],
                repository: repository
            ).ConfigureAwait(continueOnCapturedContext: false);
        }
    }
    /// <summary>Installs an extension project as the host discovers one (<c>PuckExtensionDiscovery</c>):
    /// <c>extensions/&lt;name&gt;/&lt;name&gt;.dll</c> beside its dependency manifest.</summary>
    /// <param name="repository">The checkout.</param>
    /// <param name="project">The project: its file, or the directory holding its one project file, relative to the
    /// checkout.</param>
    /// <param name="output">The assembled folder.</param>
    /// <param name="verb">The verb narrating the publish.</param>
    /// <param name="cancellationToken">Ends the publish.</param>
    /// <returns>The extension's name.</returns>
    /// <exception cref="InvalidOperationException">The project names no project file, or the publish failed.</exception>
    public static async Task<string> ExtensionAsync(string repository, string project, string output, string verb, CancellationToken cancellationToken) {
        var path = Path.GetFullPath(path: Path.Combine(path1: repository, path2: project));
        var file = (Directory.Exists(path: path) ? Directory.EnumerateFiles(path: path, searchPattern: "*.csproj").SingleOrDefault() : path);

        if ((file is null) || !File.Exists(path: file)) {
            throw new InvalidOperationException(message: $"--extension {project} names no project.");
        }

        var name = Path.GetFileNameWithoutExtension(path: file);

        Console.WriteLine(value: $"{verb}: installing the extension {name}.");
        _ = await CliProcess.RunCheckedAsync(
            arguments: ["publish", CliOptions.NoNodeReuse, "--disable-build-servers", file, "-c", "Release", "--nologo", "-o", Path.Combine(path1: output, path2: "extensions", path3: name)],
            cancellationToken: cancellationToken,
            fileName: "dotnet",
            timeout: Timeout,
            workingDirectory: repository
        ).ConfigureAwait(continueOnCapturedContext: false);
        return name;
    }
}
