using System.Diagnostics;
using Puck.Abstractions;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Tests;

/// <summary>CONTRACT UNDER TEST: the CLI composes installed extensions only for a verb that reads them, and refuses an
/// unusable installation by name instead of failing every verb, and only from a folder the person enrolled. Each law runs
/// the real <c>puck</c> process in a scratch checkout, so the only installation it can find is the one the law lays out
/// (<see cref="CliExtensions"/>).</summary>
public sealed class ExtensionLoadingLawTests {
    private const string Azure = "Puck.Cli.Azure";
    private const string InstallCommand = "dotnet publish src/Puck.Cli.Azure -c Release -o";

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(string workingDirectory, params string[] arguments) {
        var start = new ProcessStartInfo(fileName: "dotnet") {
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            WorkingDirectory = workingDirectory,
        };

        start.ArgumentList.Add(item: CliPaths.Tool);
        foreach (var argument in arguments) { start.ArgumentList.Add(item: argument); }
        using var process = Process.Start(startInfo: start)!;
        var token = TestContext.Current.CancellationToken;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken: token);
        var error = process.StandardError.ReadToEndAsync(cancellationToken: token);

        await process.WaitForExitAsync(cancellationToken: token);
        return (process.ExitCode, await output, await error);
    }
    // A scratch checkout enrolled for this user while the law runs, which is what puts its extensions/ in the CLI's reach.
    private static Enrolment Enrolled(TemporaryDirectory directory) {
        _ = directory.WriteText(name: "Puck.slnx", text: "<Solution />");
        return new Enrolment(checkout: directory.RootPath);
    }
    private sealed class Enrolment : IDisposable {
        private readonly string m_checkout;

        public Enrolment(string checkout) {
            m_checkout = checkout;
            _ = WorldFolderTrust.Process.Enroll(checkout: checkout);
        }

        public void Dispose() => WorldFolderTrust.Process.Withdraw(checkout: m_checkout);
    }
    // An installation of the Azure extension whose private copy of Puck.Cli.Core is the CLI's own, or another Puck
    // assembly under that name, which a build of other sources would carry.
    private static string Install(string root, bool stale) {
        var installation = Directory.CreateDirectory(path: Path.Combine(path1: root, path2: CliExtensions.DirectoryName, path3: Azure)).FullName;

        File.Copy(destFileName: Path.Combine(path1: installation, path2: $"{Azure}.dll"), sourceFileName: Path.Combine(path1: AppContext.BaseDirectory, path2: "Puck.Abstractions.dll"));
        File.Copy(destFileName: Path.Combine(path1: installation, path2: "Puck.Cli.Core.dll"), sourceFileName: Path.Combine(path1: AppContext.BaseDirectory, path2: (stale ? "Puck.Abstractions.dll" : "Puck.Cli.Core.dll")));
        return installation;
    }

    // Before: the root composed every installation while building the tree, outside the exit guard, so one stray
    // assembly failed `puck search` with an unhandled exception.
    [Fact]
    public async Task AStrayAssemblyBreaksNoVerbThatReadsNoExtension() {
        using var temporary = new TemporaryDirectory(prefix: "puck-extension-stray-");
        using var enrolment = Enrolled(directory: temporary);
        var extensions = Directory.CreateDirectory(path: Path.Combine(path1: temporary.RootPath, path2: CliExtensions.DirectoryName)).FullName;
        var source = Directory.CreateDirectory(path: Path.Combine(path1: temporary.RootPath, path2: "source")).FullName;

        File.Copy(destFileName: Path.Combine(path1: extensions, path2: "stray.dll"), sourceFileName: Path.Combine(path1: AppContext.BaseDirectory, path2: "Puck.Abstractions.dll"));
        File.WriteAllText(contents: "text\n", path: Path.Combine(path1: source, path2: "note.txt"));

        var search = await RunAsync(arguments: ["search", "--files", "source"], workingDirectory: temporary.RootPath);

        Assert.Equal(expected: CliExit.Success, actual: search.ExitCode);
        Assert.Contains(actualString: search.Output, expectedSubstring: "note.txt");

        var azure = await RunAsync(arguments: ["azure", "--help"], workingDirectory: temporary.RootPath);

        Assert.Equal(expected: CliExit.Refused, actual: azure.ExitCode);
        Assert.Contains(actualString: azure.Error, expectedSubstring: "stray.dll");
        Assert.DoesNotContain(actualString: azure.Error, expectedSubstring: "Unhandled exception");
    }
    // Before: with no installation the verb did not exist, so `puck azure` was an unknown verb with no word of where it
    // comes from.
    [Fact]
    public async Task AMissingExtensionVerbIsRefusedWithTheCommandThatInstallsIt() {
        using var temporary = new TemporaryDirectory(prefix: "puck-extension-missing-");

        var listing = await RunAsync(arguments: ["--help"], workingDirectory: temporary.RootPath);

        Assert.Contains(actualString: listing.Output, expectedSubstring: "azure");

        foreach (var arguments in new string[][] { ["azure", "--help"], ["azure", "deploy-applications", "--commit", "0"] }) {
            var azure = await RunAsync(arguments: arguments, workingDirectory: temporary.RootPath);

            Assert.Equal(expected: CliExit.Refused, actual: azure.ExitCode);
            Assert.StartsWith(actualString: azure.Error, expectedStartString: "puck azure: the Puck.Cli.Azure extension is not installed");
            Assert.Contains(actualString: azure.Error, expectedSubstring: InstallCommand);
        }
    }
    // Before: a hand-published copy built from older sources loaded and ran against contracts it was not compiled for.
    [Fact]
    public async Task AnExtensionBuiltFromOtherSourcesIsRefusedEverywhereItIsRead() {
        using var temporary = new TemporaryDirectory(prefix: "puck-extension-stale-");
        using var enrolment = Enrolled(directory: temporary);

        _ = Install(root: temporary.RootPath, stale: true);

        var azure = await RunAsync(arguments: ["azure", "--help"], workingDirectory: temporary.RootPath);

        Assert.Equal(expected: CliExit.Refused, actual: azure.ExitCode);
        Assert.Contains(actualString: azure.Error, expectedSubstring: "built against other sources than this CLI (Puck.Cli.Core.dll differs)");
        Assert.Contains(actualString: azure.Error, expectedSubstring: InstallCommand);

        var host = await RunAsync(arguments: ["deployment", "status", "--host", "azure"], workingDirectory: temporary.RootPath);

        Assert.Equal(expected: CliExit.Refused, actual: host.ExitCode);
        Assert.Contains(actualString: host.Error, expectedSubstring: "built against other sources than this CLI");
    }
    // Before: extensions/ under the working directory was searched first, so a verb run in a downloaded folder loaded that
    // folder's native code. A folder that looks like a checkout is no more trusted than one that does not.
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public async Task AFolderNobodyEnrolledIsNeverSearched(bool checkout) {
        using var temporary = new TemporaryDirectory(prefix: "puck-extension-planted-");

        if (checkout) { _ = temporary.WriteText(name: "Puck.slnx", text: "<Solution />"); }
        _ = Install(root: temporary.RootPath, stale: true);
        var azure = await RunAsync(arguments: ["azure", "--help"], workingDirectory: temporary.RootPath);

        Assert.Equal(expected: CliExit.Refused, actual: azure.ExitCode);
        Assert.StartsWith(actualString: azure.Error, expectedStartString: "puck azure: the Puck.Cli.Azure extension is not installed");
        Assert.DoesNotContain(actualString: azure.Error, expectedSubstring: PuckPaths.Slashed(path: Path.Combine(path1: temporary.RootPath, path2: "extensions") + "'"));
    }
    // The staleness check refuses only what differs: an installation carrying the CLI's own copies passes it.
    [Fact]
    public void OnlyACopyThatDiffersFromTheCliMakesAnInstallationStale() {
        using var temporary = new TemporaryDirectory(prefix: "puck-extension-mvid-");
        var current = Install(root: Path.Combine(path1: temporary.RootPath, path2: "current"), stale: false);
        var stale = Install(root: Path.Combine(path1: temporary.RootPath, path2: "stale"), stale: true);

        Assert.Null(@object: CliExtensions.StaleAssembly(hostDirectory: AppContext.BaseDirectory, installation: current));
        Assert.Equal(expected: "Puck.Cli.Core.dll", actual: CliExtensions.StaleAssembly(hostDirectory: AppContext.BaseDirectory, installation: stale));
    }
}
