using System.Diagnostics;
using Puck.Cli.Automation;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Release.Tests.Automation;

/// <summary>CONTRACT UNDER TEST: a deploying controller speaks the spelling the installed host release knows. A release
/// built before the CLI named its hosting programs <c>silo</c> and its deployment verbs <c>deployment</c> answers to
/// <c>world host</c> (with <c>status</c> spelled <c>probe</c>) and <c>world release</c>, and a deployment group retains
/// such releases until every group has rolled past them, so the guest commands (<see cref="WorldHostLayout.SiloFunction"/>)
/// and a qualification leg (<see cref="WorldHostLayout.ExerciseVerb"/>) ask the installed CLI's help which it knows.</summary>
public sealed class InstalledSpellingLawTests {
    private const string NewHelp = "Description:\n  Run the programs a hosting machine runs.\n\nUsage:\n  puck silo [command] [options]\n";
    private const string OldHelp = "Description:\n  The Puck developer CLI: every repository operation is a verb here.\n\nUsage:\n  puck [command] [options]\n";

    [Fact]
    public void AQualificationLegSpeaksTheInstalledEnginesSpelling() {
        Assert.Equal(expected: ["deployment", "exercise"], actual: WorldHostLayout.ExerciseVerb(help: "Usage:\n  puck deployment [command] [options]\n"));
        Assert.Equal(expected: ["world", "release", "exercise"], actual: WorldHostLayout.ExerciseVerb(help: OldHelp));
    }
    [InlineData(true)]
    [InlineData(false)]
    [Theory]
    public async Task AGuestCommandSpeaksTheInstalledCliSpelling(bool knowsSilo) {
        var shell = (OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(folder: Environment.SpecialFolder.ProgramFiles), "Git", "usr", "bin", "sh.exe")
            : "/bin/sh");

        if (!File.Exists(path: shell)) {
            Assert.Skip(reason: $"no POSIX shell at {shell}");
        }

        using var directory = new TemporaryDirectory(prefix: "puck-silo-spelling-");
        // A stand-in for the installed CLI: it answers `silo --help` as a CLI that knows (or predates) silo does, and
        // echoes every other command line it is given.
        var cli = directory.WriteText(name: "puck", text: ("#!/bin/sh\n" +
            $"if [ \"$2\" = --help ]; then printf '%s' '{(knowsSilo ? NewHelp : OldHelp)}'; exit 0; fi\n" +
            "echo \"ran: $*\"\n"));

        if (!OperatingSystem.IsWindows()) {
            File.SetUnixFileMode(mode: (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute), path: cli);
        }

        var start = new ProcessStartInfo(fileName: shell) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };

        start.ArgumentList.Add(item: "-c");
        start.ArgumentList.Add(item: $"{WorldHostLayout.SiloFunction(executable: cli.Replace(oldChar: '\\', newChar: '/'))}\npuck_silo status\npuck_silo request POST '/release/x' --timeout-seconds 5\n");
        using var process = Process.Start(startInfo: start)!;
        var output = await process.StandardOutput.ReadToEndAsync(cancellationToken: TestContext.Current.CancellationToken);
        var error = await process.StandardError.ReadToEndAsync(cancellationToken: TestContext.Current.CancellationToken);

        await process.WaitForExitAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(condition: (process.ExitCode == 0), userMessage: error);
        Assert.Equal(
            expected: (knowsSilo
                ? "ran: silo status\nran: silo request POST /release/x --timeout-seconds 5\n"
                : "ran: world host probe\nran: world host request POST /release/x --timeout-seconds 5\n"),
            actual: output.ReplaceLineEndings(replacementText: "\n")
        );
    }
}
