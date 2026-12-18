using System.Diagnostics;
using Puck.Confinement;
using Xunit;

namespace Puck.Launcher.Tests.Release;

/// <summary>Runs the real stub over an install root, as an icon does: no arguments. The versions it starts are programs of
/// the operating system that end at once, one well and one badly.</summary>
public sealed class StubStartLawTests : IDisposable {
    private const string Application = "app";

    private readonly TempStagingRoot m_root = new();

    private static string Good => (OperatingSystem.IsWindows() ? Path.Combine(path1: Environment.SystemDirectory, path2: "hostname.exe") : "/bin/true");
    private static string Bad => (OperatingSystem.IsWindows() ? Path.Combine(path1: Environment.SystemDirectory, path2: "where.exe") : "/bin/false");
    private string Install => Path.Combine(path1: m_root.RootPath, path2: "install");
    private string Logs => Path.Combine(path1: m_root.RootPath, path2: "logs");

    public void Dispose() => m_root.Dispose();

    private void Lay(string version, string program, bool proven) {
        _ = InstallSeed.Install(installRoot: Install, proven: proven, version: version);
        File.Copy(destFileName: Path.Combine(Install, InstallLayout.VersionsDirectoryName, version, InstallLayout.ExecutableFileName(name: Application)), sourceFileName: program);
    }
    private async Task<(int ExitCode, string Error)> StartAsync(string? logs, params string[] arguments) {
        var built = Path.GetDirectoryName(path: typeof(Puck.Launcher.Stub.StubInstall).Assembly.Location)!;

        foreach (var file in Directory.EnumerateFiles(path: built, searchPattern: "Puck.Launcher.Stub.*").Append(element: Path.Combine(path1: built, path2: "Puck.Confinement.dll"))) {
            File.Copy(destFileName: Path.Combine(path1: Install, path2: Path.GetFileName(path: file)), overwrite: true, sourceFileName: file);
        }
        File.WriteAllBytes(bytes: new StubConfiguration(AppExecutableFileName: InstallLayout.ExecutableFileName(name: Application), LogsDirectory: logs, MaxAttempts: 2).Serialize(), path: Path.Combine(path1: Install, path2: InstallLayout.StubConfigFileName));
        using var stub = Process.Start(startInfo: new ProcessStartInfo(arguments: [Path.Combine(path1: Install, path2: "Puck.Launcher.Stub.dll"), .. arguments], fileName: "dotnet") { CreateNoWindow = true, RedirectStandardError = true, RedirectStandardInput = true, RedirectStandardOutput = true })!;

        stub.StandardInput.Close();
        var output = stub.StandardOutput.ReadToEndAsync(cancellationToken: TestContext.Current.CancellationToken);
        var error = await stub.StandardError.ReadToEndAsync(cancellationToken: TestContext.Current.CancellationToken);

        await stub.WaitForExitAsync(cancellationToken: TestContext.Current.CancellationToken);
        _ = await output;
        return (stub.ExitCode, error);
    }

    [Fact]
    public async Task OneStartFromAnIconOutlastsAnUpdateThatDoesNotStart() {
        Lay(program: Good, proven: true, version: "1.0.0");
        Lay(program: Bad, proven: false, version: "1.1.0");
        var (exitCode, error) = await StartAsync(logs: Logs);

        Assert.True(condition: (exitCode == 0), userMessage: error);
        Assert.Equal(actual: InstallSeed.Current(installRoot: Install), expected: "1.0.0");
        Assert.Equal(actual: Assert.Single(collection: InstallSeed.Policy(installRoot: Install).RejectedPayloads).Version, expected: "1.1.0");
        // The log says what nobody saw: both versions, and how the first one ended.
        var log = File.ReadAllText(path: Assert.Single(collection: Directory.GetFiles(path: Logs)));

        Assert.Contains(actualString: log, expectedSubstring: "launching version 1.1.0");
        Assert.Contains(actualString: log, expectedSubstring: "ended with exit code");
        Assert.Contains(actualString: log, expectedSubstring: "launching version 1.0.0");
    }
    // Arguments may be what failed, so a mistyped one costs the version one attempt and never the install.
    [Fact]
    public async Task AStartWithArgumentsIsTriedOnce() {
        Lay(program: Good, proven: true, version: "1.0.0");
        Lay(program: Bad, proven: false, version: "1.1.0");
        Assert.NotEqual(actual: (await StartAsync(arguments: ["--mistyped"], logs: Logs)).ExitCode, expected: 0);
        Assert.Equal(actual: InstallSeed.Current(installRoot: Install), expected: "1.1.0");
    }
    // The lead's condition: whatever happens to the log, the same version starts, with the same attempts on record.
    [InlineData("none")]
    [InlineData("a file in its place")]
    [InlineData("a folder nobody may write")]
    [InlineData("a name no file system takes")]
    [Theory]
    public async Task ALogThatFailsChangesNothingAboutTheStart(string fault) {
        var logs = ((fault == "none") ? null : Logs);

        switch (fault) {
            case "none": break;
            case "a file in its place": Directory.CreateDirectory(path: m_root.RootPath); File.WriteAllText(contents: "", path: Logs); break;
            case "a folder nobody may write": ReadOnly(path: Logs, readOnly: true); break;
            default: logs = (OperatingSystem.IsWindows() ? "?:\\<>|" : "/proc/nowhere/logs"); break;
        }
        try {
            Lay(program: Good, proven: true, version: "1.0.0");
            Lay(program: Bad, proven: false, version: "1.1.0");
            Assert.NotEqual(actual: (await StartAsync(arguments: ["--once"], logs: logs)).ExitCode, expected: 0);
            Assert.Equal(actual: Assert.Single(collection: InstallSeed.Policy(installRoot: Install).LaunchAttempts).Attempts, expected: 1);
            Assert.Equal(actual: (await StartAsync(logs: logs)).ExitCode, expected: 0);
            Assert.Equal(actual: InstallSeed.Current(installRoot: Install), expected: "1.0.0");
        } finally {
            if (fault == "a folder nobody may write") { ReadOnly(path: Logs, readOnly: false); }
        }
    }

    private static void ReadOnly(string path, bool readOnly) {
        var directory = Directory.CreateDirectory(path: path);

        if (!OperatingSystem.IsWindows()) {
            directory.UnixFileMode = (readOnly ? (UnixFileMode.UserRead | UnixFileMode.UserExecute) : (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
            return;
        }
        var security = directory.GetAccessControl();
        var rule = new System.Security.AccessControl.FileSystemAccessRule(
            fileSystemRights: (System.Security.AccessControl.FileSystemRights.CreateFiles | System.Security.AccessControl.FileSystemRights.CreateDirectories),
            identity: new System.Security.Principal.SecurityIdentifier(domainSid: null, sidType: System.Security.Principal.WellKnownSidType.WorldSid),
            type: System.Security.AccessControl.AccessControlType.Deny
        );

        if (readOnly) { security.AddAccessRule(rule: rule); } else { _ = security.RemoveAccessRule(rule: rule); }
        directory.SetAccessControl(directorySecurity: security);
    }
}
