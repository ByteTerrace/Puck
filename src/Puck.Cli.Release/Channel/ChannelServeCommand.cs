using System.CommandLine;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Puck.Cli.Channel;

/// <summary><c>puck channel serve</c>: serves a channel tree (the release channels <c>channel release</c> and <c>channel
/// push --to</c> write, cache sets, the official tree <c>official build</c> writes) over HTTP until Ctrl+C: to this machine,
/// or with <c>--lan</c> to the machines beside it, which then install and update from it. An interrupted download goes on
/// where it stopped (ranges). An object under <c>objects/sha256/</c> carries no extension, so its content type comes from an
/// official manifest that names it. CORS is permissive so the portal's development server can fetch across
/// origins.</summary>
public static class ChannelServeCommand {
    private const string Verb = "channel serve";
    private const int DefaultPort = 61102;

    /// <summary>Returns the addresses a server listens on.</summary>
    /// <param name="lan">Whether the machines on this machine's network may connect.</param>
    /// <returns>The loopback address, and with <paramref name="lan"/> this machine's own network addresses.</returns>
    public static IReadOnlyList<IPAddress> Addresses(bool lan) => (lan ? [IPAddress.Loopback, .. LanAddresses()] : [IPAddress.Loopback]);

    // This machine's own addresses on the networks it can be reached from. Each is bound by itself, never "any address", so
    // the server stands where the person asked for it and nowhere else.
    private static IEnumerable<IPAddress> LanAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(predicate: static network => ((network.OperationalStatus == OperationalStatus.Up) && (network.NetworkInterfaceType != NetworkInterfaceType.Loopback) &&
            network.GetIPProperties().GatewayAddresses.Any(predicate: static gateway => (gateway.Address.AddressFamily == AddressFamily.InterNetwork))))
        .SelectMany(selector: static network => network.GetIPProperties().UnicastAddresses)
        .Select(selector: static unicast => unicast.Address)
        .Where(predicate: static address => (address.AddressFamily == AddressFamily.InterNetwork))
        .Distinct();
    private static async Task<int> RunAsync(int port, string tree, bool lan, int? megabits, CancellationToken cancellationToken) {
        var root = Path.GetFullPath(path: tree);

        if (!Directory.Exists(path: root)) { return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: root), why: "the tree directory does not exist."); }
        if (megabits is <= 0) { return CliExit.Refuse(verb: Verb, what: $"--limit-mbit {megabits}", why: "is not a rate."); }

        var bound = Addresses(lan: lan);

        if (lan && (bound.Count == 1)) { return CliExit.Refuse(verb: Verb, what: "--lan", why: "found no network this machine can be reached from."); }

        ChannelServer server;

        try {
            server = await ChannelServer.StartAsync(addresses: bound, cancellationToken: cancellationToken, port: port, roots: [root]).ConfigureAwait(continueOnCapturedContext: false);
        } catch (IOException exception) {
            return CliExit.Refuse(verb: Verb, what: $"port {port}", why: $"cannot listen: {exception.Message}");
        }
        await using var stopped = server.ConfigureAwait(continueOnCapturedContext: false);

        server.Megabits = megabits;
        Console.Out.WriteLine(value: $"{Verb}: serving {CliPaths.ToDisplay(fullPath: root)} at {string.Join(separator: ", ", values: bound.Select(selector: address => $"http://{address}:{port}"))}{((megabits is null) ? string.Empty : string.Create(provider: CultureInfo.InvariantCulture, handler: $", held to {megabits} Mbit/s"))} (Ctrl+C to stop).");
        Offer(address: $"http://{bound[^1]}:{port}", lan: lan, root: root);
        try {
            await Task.Delay(cancellationToken: cancellationToken, delay: Timeout.InfiniteTimeSpan).ConfigureAwait(continueOnCapturedContext: false);
        } catch (OperationCanceledException) { }
        return CliExit.Success;
    }
    // The lines a person types on another machine, for each signed release the tree holds.
    private static void Offer(string root, string address, bool lan) {
        foreach (var channel in Directory.EnumerateDirectories(path: root).Select(selector: static path => Path.GetFileName(path: path)).Order(comparer: StringComparer.Ordinal)) {
            if (ChannelServer.Release(channel: channel, root: root) is not { } release) { continue; }
            var downloads = new ChannelDownloads(Address: address, Anchor: release.Anchor, Manifest: release.Manifest);

            Console.Out.WriteLine(value: $"{Verb}: {release.Manifest.App} {release.Manifest.Version} on '{channel}', signed by {release.Anchor.Domain}.");
            Console.Out.WriteLine(value: $"  Open on the other machine   {address}/{channel}/");
            Console.Out.WriteLine(value: $"  or type, on Linux           {downloads.ShellLine}");
            Console.Out.WriteLine(value: $"  or type, in PowerShell      {downloads.PowerShellLine}");
        }
        Console.Out.WriteLine(value: (lan
            ? $"{Verb}: every machine on this network can read the tree while this runs. If one cannot reach it, this machine's firewall still holds the port."
            : $"{Verb}: only this machine can read it; --lan serves the machines on its network too."));
    }

    /// <summary>Creates the <c>channel serve</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() {
        var portOption = CliOptions.Count(defaultValue: DefaultPort, description: "The port to listen on, 1 to 65535.", maximum: 65535, minimum: 1, name: "--port");
        var treeOption = new Option<string>(name: "--tree") { Description = "The channel tree's root.", Required = true };
        var lanOption = new Option<bool>(name: "--lan") { Description = "Also listen on this machine's own network addresses, so other machines install and update from it. Absent, nothing beyond this machine can connect." };
        var limitOption = new Option<int?>(name: "--limit-mbit") { Description = "Hold every connection together to this many megabits a second, to see what a person on such a line waits." };
        var command = new Command(
            description: "Serve a channel tree (release channels, cache sets, an official tree) over HTTP until Ctrl+C: to this machine, or with --lan to the machines on its network.",
            name: "serve"
        ) { lanOption, limitOption, portOption, treeOption };

        command.Detail(detail: """
            Serves every file under <tree> by its path (a channel or builds manifest.json, and every object under
            objects/sha256/...), answering requests concurrently and byte ranges, so an interrupted download goes on where
            it stopped. For each signed release it also serves <channel>/, a page with one download for each platform: the
            installer on Windows, and a desktop entry that fetches it on a Steam Deck or another Linux desktop. Opened, each
            installs this channel with nothing to type, trusting the root key the download names, as a test channel's. A
            tester can type one line instead, which is printed too. Content-Type comes from an enclosing
            official manifest's own per-object contentType when one names the object, application/octet-stream otherwise;
            Cache-Control is immutable for an object, max-age=60 for the rest. CORS is permissive
            (Access-Control-Allow-Origin: *).

            Exit codes: 0 stopped; 2 the tree does not exist, --lan found no network, or the port cannot be listened on.
            """);
        command.SetAction(action: (parseResult, cancellationToken) => RunAsync(
            cancellationToken: cancellationToken,
            lan: parseResult.GetValue(option: lanOption),
            megabits: parseResult.GetValue(option: limitOption),
            port: parseResult.GetRequiredValue(option: portOption),
            tree: parseResult.GetRequiredValue(option: treeOption)
        ));
        return command;
    }
}
