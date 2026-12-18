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
    // Excerpts from puck silo --help, puck deployment --help and puck --help (a81d61e71b).
    // The synthetic legacy response returns root help. Listing a verb there must not count as its usage.
    private const string SiloHelp = "Usage:\n  puck silo [command] [options]\n";
    private const string DeploymentHelp = "Usage:\n  puck deployment [command] [options]\n";
    private const string RootHelp = """
        Usage:
          puck [command] [options]

        Commands:
          deployment                Prepare, deploy, roll back, inspect and recover a hosted-world deployment group through an installed release host.
          silo                      Run the programs a hosting machine runs from its installed host release (its bootstrap, services and guest commands), or probe a deployed world's QUIC endpoint.
        """;

    [Fact]
    public void AQualificationLegSpeaksTheInstalledEnginesSpelling() {
        Assert.Equal(expected: ["deployment", "exercise"], actual: WorldHostLayout.ExerciseVerb(help: DeploymentHelp));
        Assert.Equal(expected: ["world", "release", "exercise"], actual: WorldHostLayout.ExerciseVerb(help: RootHelp));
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
        var cli = directory.WriteText(name: "puck", text: "#!/bin/sh\nif [ \"$2\" = --help ]; then printf '%s' \"$FIXTURE_HELP\"; exit 0; fi\necho \"ran: $*\"\n");

        if (!OperatingSystem.IsWindows()) {
            File.SetUnixFileMode(mode: UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, path: cli);
        }

        var start = new ProcessStartInfo(fileName: shell) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };

        // Launching Git's sh.exe directly skips the PATH setup Git performs for its hooks.
        // The guest function needs the grep beside that shell even from an ordinary Windows terminal.
        if (OperatingSystem.IsWindows()) {
            start.Environment["PATH"] = $"{Path.GetDirectoryName(path: shell)}{Path.PathSeparator}{start.Environment["PATH"]}";
        }
        start.Environment["FIXTURE_HELP"] = (knowsSilo ? SiloHelp : RootHelp);
        start.ArgumentList.Add(item: "-c");
        start.ArgumentList.Add(item: $"{WorldHostLayout.SiloFunction(executable: cli.Replace(newChar: '/', oldChar: '\\'))}\npuck_silo status\npuck_silo request POST '/release/x' --timeout-seconds 5\n");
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
