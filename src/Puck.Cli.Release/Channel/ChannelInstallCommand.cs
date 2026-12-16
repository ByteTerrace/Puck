using System.CommandLine;
using Puck.Cli.Automation;

namespace Puck.Cli.Channel;

/// <summary><c>puck channel install</c>: installs a signed host release's payload for this machine's runtime into an
/// install root exactly as a hosting machine does: the installer the release carries, fetched by its pin, installs the
/// release's signed manifest by its pin (<see cref="WorldHostRelease"/>).</summary>
public static class ChannelInstallCommand {
    private const string Verb = "channel install";

    /// <summary>Creates the <c>channel install</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() {
        var tree = new Argument<string>(name: "tree") { Description = "The signed release tree (`puck channel push` signed its server channel)." };
        var to = new Option<string>(name: "--to") { Description = "The install root.", Required = true };
        var source = new Option<string?>(name: "--source") { Description = "The address the tree is published at; absent, the tree itself." };
        var command = new Command(description: "Install a signed host release's payload for this machine's runtime into an install root exactly as a hosting machine does, and print the installed version's directory.", name: "install") { tree, to, source };

        command.Detail(detail: """
            The installer the release carries is fetched by its pin from --source (or the tree) and checked against it, then
            installs the release's signed manifest by its pin into --to.

            Exit codes: 0 installed, and the version's directory is printed; 1 the release did not verify (unsigned, no
            trust anchor, no payload for this runtime, an installer that does not match its pin) or the installer failed;
            2 the tree or the source could not be read.
            """);
        command.SetAction(action: async (parse, token) => {
            var root = Path.GetFullPath(path: parse.GetRequiredValue(argument: tree));

            try {
                var release = WorldHostRelease.FromTree(rid: System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier, source: ((parse.GetValue(option: source) is { } address) ? (Puck.Launcher.Release.ChannelSubscription.IsHttpSource(source: address) ? address : Path.GetFullPath(path: address)) : root), tree: root);

                Console.Out.WriteLine(value: await release.InstallAsync(cancellationToken: token, installRoot: parse.GetRequiredValue(option: to)).ConfigureAwait(continueOnCapturedContext: false));
                return CliExit.Success;
            } catch (Exception exception) when ((exception is InvalidDataException or InvalidOperationException)) {
                Console.Error.WriteLine(value: $"puck {Verb}: {exception.Message}");
                return CliExit.Failed;
            } catch (Exception exception) when ((exception is IOException or HttpRequestException or UnauthorizedAccessException)) {
                return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: root), why: exception.Message);
            }
        });
        return command;
    }
}
