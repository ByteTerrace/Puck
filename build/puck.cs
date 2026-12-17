#:property PublishAot=true
#:property AssemblyName=puck
#:property NoWarn=CS1591
using System.Diagnostics;
using Puck;
using Puck.Cli;

// The installed PATH image. Only misses need the managed helper and its build lease. Keep the caller's
// working directory, console and all three streams (including a long-lived MCP or LSP client's stdin).
try {
    var checkout = SourceTreeStamp.CheckoutAbove(start: Environment.CurrentDirectory);
    var sources = ((checkout is null) ? null : await CliSources.ReadAsync(checkout: checkout));
    using var hit = sources?.Store.OpenPublished(key: sources.Key, artifactName: CliSources.Entry);
    var start = new ProcessStartInfo(fileName: "dotnet") { UseShellExecute = false };

    if (hit is null) {
        var root = AppContext.BaseDirectory;
        var helper = File.ReadAllText(path: Path.Combine(path1: root, path2: "puck-helper")).Trim();

        if (!Guid.TryParseExact(input: helper, format: "N", result: out _)) { throw new IOException(message: "Invalid puck-helper installation."); }
        start.ArgumentList.Add(item: Path.Combine(path1: root, path2: helper, path3: CliSources.Entry));
        if (checkout is not null) { start.ArgumentList.Add(item: "--resolve-cli"); }
    } else {
        start.ArgumentList.Add(item: hit.Path);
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
}
