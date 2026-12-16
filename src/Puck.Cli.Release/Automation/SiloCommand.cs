using System.CommandLine;
using System.Net.Quic;
using System.Security.Authentication;

namespace Puck.Cli.Automation;

/// <summary><c>puck silo</c>: the programs a hosting machine runs from the host release it installed (its bootstrap, its
/// services and the guest commands a deploying controller sends it), and the QUIC probe that proves a deployed world
/// answers with its key. A server is a World configured to host: the machine installs its release from a signed channel
/// through the same installer and update chain a player's machine uses (<c>puck channel install</c>), and systemd runs the
/// installed CLI's <c>silo serve</c> and <c>silo tls</c> directly.</summary>
public static class SiloCommand {
    /// <summary>Creates the <c>silo</c> verb.</summary>
    /// <param name="clock">The CLI host's clock, which bounds the probe.</param>
    /// <returns>The verb.</returns>
    public static Command Create(TimeProvider clock) => new(description: "Run the programs a hosting machine runs from its installed host release (its bootstrap, services and guest commands), or probe a deployed world's QUIC endpoint.", name: "silo") {
        Serve(), Install(), Tls(), Guard(), Request(), Status(), Probe(clock: clock),
    };

    private static Command Install() {
        var command = new Command(description: $"A hosting machine's bootstrap, run as root from the version its installer installed under {WorldHostLayout.InstallRoot}, with the protected bootstrap (base64 JSON) on standard input: read the retained inputs it pins, check the boot guard under the release lock, write the configuration and credentials, start the sandboxed units and wait for private health (and the TLS front).", name: "install");

        command.Detail(detail: "Exit codes: 0 the candidate is ready; 1 the bootstrap was refused or the candidate did not become ready; 2 this machine is not Linux.");
        command.SetAction(action: async (parse, token) => {
            if (!OperatingSystem.IsLinux()) { return CliExit.Refuse(verb: "silo install", what: "this machine", why: "is not Linux; a hosting machine runs its units under systemd."); }
            try {
                var encoded = (await Console.In.ReadToEndAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false)).Trim();

                return await WorldHostInstall.RunAsync(bootstrap: WorldHostBootstrap.Decode(value: encoded), cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);
            } catch (Exception exception) when ((exception is not OperationCanceledException)) {
                Console.Error.WriteLine(value: $"puck silo install: refused: {exception.Message}");
                return CliExit.Failed;
            }
        });
        return command;
    }
    private static Command Serve() {
        var silo = new Option<string>(name: "--silo") { Description = "The silo document.", Required = true };
        var mcp = new Option<string?>(name: "--mcp") { Description = "The remote MCP configuration, for a host that exposes the MCP front." };
        var extensions = new Option<string?>(name: "--extensions-dir") { Description = "The one extensions directory to search; absent, the release's own." };
        var command = new Command(description: "Run the silo a hosting machine serves, with its installed world extensions; its unit runs this.", name: "serve") { silo, mcp, extensions };

        command.SetAction(action: (parse, token) => Puck.World.Silo.WorldSiloApplication.RunAsync(cancellationToken: token, args: [
            "--silo", parse.GetRequiredValue(option: silo),
            .. ((parse.GetValue(option: mcp) is { } http) ? (string[])["--mcp", http] : []),
            .. ((parse.GetValue(option: extensions) is { } directory) ? (string[])["--extensions-dir", directory] : []),
        ]));
        return command;
    }
    private static Command Tls() {
        var machine = new Option<string>(name: "--machine") { Description = "The machine record.", Required = true };
        var command = new Command(description: "Keep the MCP front's TLS state in the owner's store, and report readiness to systemd once the front may start; its unit runs this.", name: "tls") { machine };

        command.Detail(detail: "Runs until stopped. Exit codes: 0 stopped; 2 this machine is not Linux.");
        command.SetAction(action: async (parse, token) => {
            if (!OperatingSystem.IsLinux()) { return CliExit.Refuse(verb: "silo tls", what: "this machine", why: "is not Linux."); }
            try {
                await WorldHostTlsKeeper.RunAsync(cancellationToken: token, machinePath: parse.GetRequiredValue(option: machine)).ConfigureAwait(continueOnCapturedContext: false);
            } catch (OperationCanceledException) { }
            return CliExit.Success;
        });
        return command;
    }
    private static Command Guard() {
        var request = new Argument<string>(name: "request") { Description = "The base64 JSON guard request." };
        var command = new Command(description: $"Refuse a delayed effect whose release operation is no longer current; the caller holds {WorldHostLayout.ReleaseLock}.", name: "guard") { request };

        command.Detail(detail: "Exit codes: 0 the effect may run; 1 refused: the operation is no longer current, or the guard could not read the group record.");
        command.SetAction(action: async (parse, token) => {
            try {
                return await WorldHostGuest.GuardAsync(cancellationToken: token, request: parse.GetRequiredValue(argument: request)).ConfigureAwait(continueOnCapturedContext: false);
            } catch (Exception exception) when ((exception is not OperationCanceledException)) {
                Console.Error.WriteLine(value: $"puck silo guard: refused: {exception.Message}");
                return CliExit.Failed;
            }
        });
        return command;
    }
    private static Command Status() {
        var command = new Command(description: "Print the machine's engine, whether its silo runs, its release status and its private health as one JSON object.", name: "status");

        command.SetAction(action: (parse, token) => WorldHostGuest.ProbeAsync(cancellationToken: token));
        return command;
    }
    private static Command Request() {
        var method = new Argument<string>(name: "method") { Description = "The HTTP method." };
        var path = new Argument<string>(name: "path") { Description = "The release-control route." };
        var timeout = CliOptions.Count(defaultValue: 30, description: "Seconds the request may take, 1 to 3600.", maximum: 3600, minimum: 1, name: "--timeout-seconds");
        var command = new Command(description: "Send one release-control request to the silo on loopback and print its body; a refusal's body goes to standard error.", name: "request") { method, path, timeout };

        command.Detail(detail: "Exit codes: 0 the silo answered success; 1 it answered a failure or did not answer in time.");
        command.SetAction(action: (parse, token) => WorldHostGuest.RequestAsync(cancellationToken: token, method: parse.GetRequiredValue(argument: method), path: parse.GetRequiredValue(argument: path), timeoutSeconds: parse.GetValue(option: timeout)));
        return command;
    }
    private static Command Probe(TimeProvider clock) {
        var host = new Argument<string>(name: "host") { Description = "The world's public host name or address." };
        var port = new Argument<int>(name: "port") { Description = "The world's QUIC port, 1 to 65535." };
        var key = new Argument<string>(name: "public-key-file") { Description = "The SubjectPublicKeyInfo the world must prove possession of." };
        var command = new Command(description: "Prove a deployed world's UDP reachability and possession of its key, rather than just a running container.", name: "probe") { host, port, key };

        port.Validators.Add(item: static result => {
            if (result.GetValueOrDefault<int>() is < 1 or > 65535) { result.AddError(errorMessage: "port must be 1 to 65535."); }
        });
        command.Detail(detail: $"Connects over QUIC within {SiloProbe.ProbeTimeout.TotalSeconds:0} seconds and requires the endpoint's certificate to carry the key. Exit codes: 0 the endpoint proved the key and closed cleanly; 1 it did not answer, refused the connection, or presented another key; 2 the key file is unreadable or this machine has no QUIC.");
        command.SetAction(action: async (parse, token) => {
            var named = $"{parse.GetRequiredValue(argument: host)}:{parse.GetRequiredValue(argument: port)}";

            try {
                return await SiloProbe.RunAsync(clock: clock, host: parse.GetRequiredValue(argument: host), keyFile: parse.GetRequiredValue(argument: key), port: parse.GetRequiredValue(argument: port)).ConfigureAwait(continueOnCapturedContext: false);
            } catch (Exception exception) when ((exception is QuicException or AuthenticationException or OperationCanceledException) && !token.IsCancellationRequested) {
                Console.Error.WriteLine(value: $"puck silo probe: {named} did not prove the expected key: {exception.Message}");
                return CliExit.Failed;
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException) {
                return CliExit.Refuse(verb: "silo probe", what: named, why: exception.Message);
            }
        });
        return command;
    }
}
