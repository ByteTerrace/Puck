using System.CommandLine;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Puck.Abstractions;
using Puck.Assets;
using Puck.Assets.Documents;
using Puck.Launcher.Release;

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

    // Every object's Content-Type is decided by the manifest that names it, never sniffed from its extensionless path,
    // collected once at startup from every channel manifest and every builds/*/manifest present under the tree.
    private static Dictionary<string, string> LoadContentTypes(string root) {
        var map = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        foreach (var manifestPath in Directory.EnumerateFiles(path: root, searchOption: SearchOption.AllDirectories, searchPattern: ChannelSubscription.ManifestFileName)) {
            OfficialManifest? manifest;

            try {
                manifest = JsonSerializer.Deserialize<OfficialManifest>(options: DocumentJsonOptions.Shared, utf8Json: File.ReadAllBytes(path: manifestPath));
            } catch (JsonException) {
                continue;
            }
            // A tree can also hold release channels: their manifest.json is another document, whose objects are served as
            // octet streams.
            if ((manifest is null) || !string.Equals(a: manifest.Schema, b: OfficialManifest.CurrentSchema, comparisonType: StringComparison.Ordinal)) { continue; }
            map[PuckPaths.Slashed(path: manifest.WorldSchemaBundle.Path)] = manifest.WorldSchemaBundle.ContentType;
            foreach (var file in manifest.Engine.Files) { map[PuckPaths.Slashed(path: file.Path)] = file.ContentType; }
            foreach (var entry in manifest.Sources) { map[PuckPaths.Slashed(path: entry.Path)] = entry.ContentType; }
            foreach (var entry in manifest.Documents) { map[PuckPaths.Slashed(path: entry.Path)] = entry.ContentType; }
            foreach (var entry in manifest.Composed) { map[PuckPaths.Slashed(path: entry.Path)] = entry.ContentType; }
            foreach (var entry in manifest.Assets) { map[PuckPaths.Slashed(path: entry.Path)] = entry.ContentType; }
        }
        return map;
    }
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
    // The signed release a channel directory holds, or null when it holds none.
    private static (ReleaseManifest Manifest, ReleaseTrustAnchor Anchor)? Release(string root, string channel) {
        try {
            var manifest = JsonSerializer.Deserialize<ReleaseManifest>(options: DocumentJsonOptions.Shared, utf8Json: File.ReadAllBytes(path: Path.Combine(path1: root, path2: channel, path3: ChannelSubscription.ManifestFileName)));
            var anchor = ChannelSubscription.ParseAnchor(bytes: File.ReadAllBytes(path: Path.Combine(path1: root, path2: channel, path3: ChannelSubscription.TrustFileName)));

            return (((anchor is not null) && (manifest?.Schema == ReleaseManifest.CurrentSchema) && (manifest.Signature is not null)) ? (manifest, anchor) : null);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) {
            return null;
        }
    }
    private static async Task HandleAsync(HttpContext context, string root, IReadOnlyDictionary<string, string> contentTypes, RateLimit? limit) {
        var request = context.Request;
        var response = context.Response;

        response.Headers.AccessControlAllowOrigin = "*";
        response.Headers.AccessControlAllowMethods = "GET, HEAD, OPTIONS";
        if (HttpMethods.IsOptions(method: request.Method)) { response.StatusCode = StatusCodes.Status204NoContent; return; }
        if (!HttpMethods.IsGet(method: request.Method) && !HttpMethods.IsHead(method: request.Method)) { response.StatusCode = StatusCodes.Status405MethodNotAllowed; return; }

        var relative = (request.Path.Value ?? string.Empty).TrimStart(trimChar: '/');

        if ((relative.Length == 0) || relative.Contains(comparisonType: StringComparison.Ordinal, value: "..")) { response.StatusCode = StatusCodes.Status400BadRequest; return; }
        // What a person downloads names the address they reached this server at, so it is written as it is asked for.
        if ((relative.Split(separator: '/') is [var channel, var name]) && (Release(channel: channel, root: root) is { } release)) {
            var downloads = new ChannelDownloads(Address: $"http://{new IPEndPoint(address: context.Connection.LocalIpAddress!.MapToIPv4(), port: context.Connection.LocalPort)}", Anchor: release.Anchor, Manifest: release.Manifest);

            if (downloads.Write(name: ((name.Length == 0) ? ChannelDownloads.Page : name)) is { } download) {
                response.ContentType = download.ContentType;
                await response.WriteAsync(cancellationToken: context.RequestAborted, text: download.Text).ConfigureAwait(continueOnCapturedContext: false);
                return;
            }
            if ((name == ChannelDownloads.Windows) && (downloads.Installer(rid: "win-x64") is { } installer)) {
                var trailer = downloads.InstallerTrailer();

                response.ContentLength = (installer.Size + trailer.LongLength);
                response.ContentType = "application/octet-stream";
                if (HttpMethods.IsHead(method: request.Method)) { return; }
                await response.SendFileAsync(cancellationToken: context.RequestAborted, fileName: ContentAddressedStore.ObjectPath(pin: ContentPin.Parse(text: installer.Hash), root: root)).ConfigureAwait(continueOnCapturedContext: false);
                await response.Body.WriteAsync(buffer: trailer, cancellationToken: context.RequestAborted).ConfigureAwait(continueOnCapturedContext: false);
                return;
            }
        }

        var path = Path.GetFullPath(path: Path.Combine(path1: root, path2: relative));

        if (!PuckPaths.IsWithin(path: path, root: root) || !File.Exists(path: path)) { response.StatusCode = StatusCodes.Status404NotFound; return; }

        var isManifest = (Path.GetFileName(path: path) == ChannelSubscription.ManifestFileName);

        // A release replaces what stands at a channel's own paths; an object never changes.
        response.Headers.CacheControl = (relative.StartsWith(comparisonType: StringComparison.Ordinal, value: "objects/") ? "public, max-age=31536000, immutable" : "max-age=60");
        if (limit is not null) { context.Features.Set<IHttpResponseBodyFeature>(instance: new StreamResponseBodyFeature(stream: new LimitedStream(inner: response.Body, limit: limit))); }
        await Results.File(
            contentType: (contentTypes.TryGetValue(key: PuckPaths.Slashed(path: relative), value: out var contentType) ? contentType : (isManifest ? "application/json" : "application/octet-stream")),
            enableRangeProcessing: true,
            path: path
        ).ExecuteAsync(httpContext: context).ConfigureAwait(continueOnCapturedContext: false);
    }
    private static async Task<int> RunAsync(int port, string tree, bool lan, int? megabits, CancellationToken cancellationToken) {
        var root = Path.GetFullPath(path: tree);

        if (!Directory.Exists(path: root)) { return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: root), why: "the tree directory does not exist."); }
        if (megabits is <= 0) { return CliExit.Refuse(verb: Verb, what: $"--limit-mbit {megabits}", why: "is not a rate."); }

        var bound = Addresses(lan: lan);

        if (lan && (bound.Count == 1)) { return CliExit.Refuse(verb: Verb, what: "--lan", why: "found no network this machine can be reached from."); }

        var contentTypes = LoadContentTypes(root: root);
        var limit = ((megabits is { } rate) ? new RateLimit(bytesPerSecond: ((rate * 1_000_000L) / 8L)) : null);
        var builder = WebApplication.CreateSlimBuilder(options: new WebApplicationOptions { ContentRootPath = root });

        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options: options => {
            options.AddServerHeader = false;
            foreach (var address in bound) { options.Listen(address: address, port: port); }
        });
        await using var server = builder.Build();

        server.Run(handler: context => HandleAsync(contentTypes: contentTypes, context: context, limit: limit, root: root));
        try {
            await server.StartAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        } catch (Exception exception) when (exception is IOException or SocketException) {
            return CliExit.Refuse(verb: Verb, what: $"port {port}", why: $"cannot listen: {exception.Message}");
        }
        Console.Out.WriteLine(value: $"{Verb}: serving {CliPaths.ToDisplay(fullPath: root)} at {string.Join(separator: ", ", values: bound.Select(selector: address => $"http://{address}:{port}"))}{((megabits is null) ? string.Empty : string.Create(provider: CultureInfo.InvariantCulture, handler: $", held to {megabits} Mbit/s"))} (Ctrl+C to stop).");
        Offer(address: $"http://{bound[^1]}:{port}", lan: lan, root: root);
        try {
            await Task.Delay(cancellationToken: cancellationToken, delay: Timeout.InfiniteTimeSpan).ConfigureAwait(continueOnCapturedContext: false);
        } catch (OperationCanceledException) { }
        using var grace = new CancellationTokenSource(delay: TimeSpan.FromSeconds(seconds: 2));

        await server.StopAsync(cancellationToken: grace.Token).ConfigureAwait(continueOnCapturedContext: false);
        return CliExit.Success;
    }
    // The lines a person types on another machine, for each signed release the tree holds.
    private static void Offer(string root, string address, bool lan) {
        foreach (var channel in Directory.EnumerateDirectories(path: root).Select(selector: static path => Path.GetFileName(path: path)).Order(comparer: StringComparer.Ordinal)) {
            if (Release(channel: channel, root: root) is not { } release) { continue; }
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

    // One line's capacity shared by every connection, as a home's is: each write takes its turn after the bytes before it.
    private sealed class RateLimit(long bytesPerSecond) {
        private readonly Lock m_gate = new();
        private long m_free = System.Diagnostics.Stopwatch.GetTimestamp();

        public TimeSpan Take(int bytes) {
            lock (m_gate) {
                var now = System.Diagnostics.Stopwatch.GetTimestamp();

                m_free = (Math.Max(val1: m_free, val2: now) + ((bytes * System.Diagnostics.Stopwatch.Frequency) / bytesPerSecond));
                return System.Diagnostics.Stopwatch.GetElapsedTime(endingTimestamp: m_free, startingTimestamp: now);
            }
        }
    }
    private sealed class LimitedStream(Stream inner, RateLimit limit) : Stream {
        private const int Piece = 65536;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() => throw new NotSupportedException();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken: cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer: buffer.AsMemory(length: count, start: offset), cancellationToken: cancellationToken).AsTask();
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) {
            while (!buffer.IsEmpty) {
                var piece = buffer[..Math.Min(val1: Piece, val2: buffer.Length)];

                await Task.Delay(cancellationToken: cancellationToken, delay: limit.Take(bytes: piece.Length)).ConfigureAwait(continueOnCapturedContext: false);
                await inner.WriteAsync(buffer: piece, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                buffer = buffer[piece.Length..];
            }
        }
    }
}
