#:property PublishAot=true
#:property AssemblyName=puck
#:property NoWarn=CS1591
using System.Diagnostics;
using Puck;
using Puck.Cli;

// The installed PATH image. Only misses need a managed helper and its build lease. Keep the caller's
// working directory, console and all three streams (including a long-lived MCP or LSP client's stdin).
BuildArtifact? held = null;

try {
    var checkout = SourceTreeStamp.CheckoutAbove(start: Environment.CurrentDirectory);
    var sources = ((checkout is null) ? null : await CliSources.ReadAsync(checkout: checkout));
    var start = new ProcessStartInfo(fileName: (SourceTreeStamp.OnPath(name: "dotnet") ?? throw new IOException(message: "dotnet is not on PATH."))) { UseShellExecute = false };

    held = sources?.Store.OpenPublished(key: sources.Key, artifactName: sources.Artifact);
    if (held is not null) {
        start.ArgumentList.Add(item: held.Path);
        // What this worktree runs while a later edit does not build. Written only when it changes.
        sources!.RememberBuild(key: held.Key);
    } else {
        // A miss builds with the published CLI the lease record names, so a lease protocol raised since
        // this launcher was installed never refuses it. Only a store with no such build needs the installed helper.
        held = sources?.OpenLeaseSpeaker() ?? CliSources.OpenHelper(directory: AppContext.BaseDirectory)
            ?? throw new IOException(message: $"The launcher in {AppContext.BaseDirectory} has no build helper. Install it again (docs/reference/cli.md#installing-the-checkouts-cli-on-path).");
        start.ArgumentList.Add(item: held.Path);
        if (checkout is not null) { start.ArgumentList.Add(item: "--resolve-cli"); }
    }
    foreach (var argument in args) { start.ArgumentList.Add(item: argument); }
    // The SDK's first telemetry probe needs registry access a sandbox may not grant.
    start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
    Console.CancelKeyPress += static (_, signal) => signal.Cancel = true;
    using var process = Process.Start(startInfo: start) ?? throw new IOException(message: "Could not launch dotnet.");

    process.WaitForExit();
    return process.ExitCode;
} catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception) {
    Console.Error.WriteLine(value: $"puck: {error.Message}");
    return 2;
} finally {
    held?.Dispose();
}
