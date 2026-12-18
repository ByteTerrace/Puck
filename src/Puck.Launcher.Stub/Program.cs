using System.Runtime.InteropServices;
using Puck.Confinement;
using Puck.Launcher.Stub;

// The stub's entire job: ask the install's release record what to launch, run it, forward the exit code. Deliberately
// exempt from the self-update mechanism it drives — a bricked stub is unrecoverable in-band and needs a reinstall, the
// same way a bricked bootloader would, which is why this stays this small.
var installRoot = AppContext.BaseDirectory.TrimEnd(
    Path.DirectorySeparatorChar,
    Path.AltDirectorySeparatorChar
);
StubConfiguration configuration;
try {
    configuration = StubConfiguration.Load(installRoot: installRoot);
} catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)) {
    Console.Error.WriteLine(value: $"[stub: could not read {InstallLayout.StubConfigFileName} — {exception.Message}]");

    return 2;
}
// The log only listens: opening it and writing to it never fail, so nothing below depends on it.
using var log = RunLog.Open(directory: configuration.LogsDirectory, name: "play");
void Say(string line) {
    Console.Error.WriteLine(value: line);
    log.Write(line: line);
}
log.Write(line: $"[stub: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, {(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 20)} MiB of memory, install {installRoot}, saves {(configuration.SavesDirectory ?? "unnamed")}]");
using var child = new StubChild(log: log);
// An explicit state folder is not the one the launcher keeps safe, so a launch that names one lowers no state floor.
var saves = (args.Any(predicate: static argument => argument.StartsWith(comparisonType: StringComparison.Ordinal, value: "--state-dir")) ? null : configuration.SavesDirectory);
while (true) {
    InstallTransaction transaction;

    try {
        transaction = InstallTransaction.Begin(cancellationToken: CancellationToken.None, installRoot: installRoot, timeout: StubInstall.LeaseWait);
    } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)) {
        Say(line: $"[stub: install is busy or unavailable — {exception.Message}]");
        return 2;
    }
    using var transactionLifetime = transaction;
    LaunchDecision decision;

    try {
        // Rejection, rollback, the state generation floor and this launch's attempt are one durable commit, made before the
        // child starts; the child's registration re-checks the record under the same lease before it runs.
        decision = transaction.SelectLaunch(maxAttempts: configuration.MaxAttempts, savesDirectory: saves);
    } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentOutOfRangeException)) {
        Say(line: $"[stub: the install's release record or saves are unavailable — {exception.Message}]");
        return 2;
    }
    foreach (var note in decision.Notes) {
        Say(line: $"[stub: {note}]");
    }
    if (decision.Version is not { } launchVersion) {
        Say(line: $"[stub: refusing to launch — {decision.Refusal}]");
        return 2;
    }
    ConfinedDirectory heldVersion;

    try {
        heldVersion = StubInstall.HoldVersion(root: transaction.Root, version: launchVersion);
    } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)) {
        Say(line: $"[stub: could not hold version {launchVersion} for its launch — {exception.Message}]");
        return 2;
    }
    // Held from before the child starts until it exits, so pruning never removes the version the child runs from.
    using var heldVersionLifetime = heldVersion;
    var executablePath = Path.Combine(
        path1: StubInstall.VersionDirectory(
            installRoot: installRoot,
            version: launchVersion
        ),
        path2: configuration.AppExecutableFileName
    );

    // Release before child startup: the child's registration waits for this lease, and the child owns update commands.
    transaction.Dispose();
    Say(line: $"[stub: launching version {launchVersion}, commit {StubInstall.SourceCommit(installRoot: installRoot, version: launchVersion)}, executable={PortablePath.Slashed(path: executablePath)}]");
    var exitCode = await child.RunAsync(arguments: args, executablePath: executablePath, installRoot: installRoot, say: Say);

    // A version that ends in failure before it ever started healthy is tried again here, up to the same attempt budget and
    // then rolled back, so one start from an icon ends in a running game. A launch with arguments is not: the arguments may
    // be what failed, and a caller that passes them reads the exit code.
    if ((exitCode == 0) || (args.Length != 0) || StubInstall.HasStarted(installRoot: installRoot, version: launchVersion)) { return exitCode; }
    Say(line: $"[stub: version {launchVersion} has never started on this machine; trying again]");
}
