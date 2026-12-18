using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Puck.Abstractions;
using Puck.Assets;
using Puck.Assets.Documents;
using Puck.Launcher.Release;

namespace Puck.Cli.Channel;

/// <summary>Serves channel trees over HTTP on the addresses it is given and no other, byte ranges included. It can be held to
/// a line's speed, taken down and made to damage a file, which is how a release is rehearsed against what happens to a real
/// download.</summary>
internal sealed class ChannelServer : IAsyncDisposable {
    private readonly Dictionary<string, string> m_contentTypes = new(comparer: StringComparer.Ordinal);
    private readonly Lock m_gate = new();

    private readonly string[] m_roots;

    private long m_free = System.Diagnostics.Stopwatch.GetTimestamp();
    private CancellationTokenSource m_connected = new();

    private bool m_isDown;
    private long m_served;
    private long m_objectBytes;
    private WebApplication? m_server;

    private ChannelServer(IReadOnlyList<string> roots, int port) {
        m_roots = [.. roots.Select(selector: Path.GetFullPath)];
        Port = port;
        foreach (var root in m_roots) { LoadContentTypes(root: root); }
    }

    /// <summary>Gets the port.</summary>
    public int Port { get; }
    /// <summary>Gets the body bytes sent so far.</summary>
    public long Served => Interlocked.Read(location: ref m_served);
    /// <summary>Gets the bytes sent from the object store. The two signed manifest reads precede the payload.</summary>
    public long ObjectBytes => Interlocked.Read(location: ref m_objectBytes);
    /// <summary>Gets or sets the megabits a second every connection together is held to, or <see langword="null"/> for no
    /// limit.</summary>
    public int? Megabits { get; set; }
    /// <summary>Gets or sets whether every file of a megabyte or more arrives with its last byte changed, as a broken disk
    /// or cache on the way sends it.</summary>
    public bool DamagesLargest { get; set; }
    /// <summary>Gets or sets whether the network is gone: every connection breaks and no new request is answered.</summary>
    public bool IsDown {
        get => m_isDown;
        set {
            m_isDown = value;
            if (value) { Interlocked.Exchange(location1: ref m_connected, value: new CancellationTokenSource()).Cancel(); }
        }
    }

    /// <summary>Starts a server.</summary>
    /// <param name="roots">The trees' roots; a path is looked for in each, in order.</param>
    /// <param name="addresses">The addresses to listen on.</param>
    /// <param name="port">The port.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    /// <returns>The running server.</returns>
    /// <exception cref="IOException">The port cannot be listened on.</exception>
    public static async Task<ChannelServer> StartAsync(IReadOnlyList<string> roots, IReadOnlyList<IPAddress> addresses, int port, CancellationToken cancellationToken) {
        var channel = new ChannelServer(port: port, roots: roots);
        var builder = WebApplication.CreateSlimBuilder();

        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options: options => {
            options.AddServerHeader = false;
            foreach (var address in addresses) { options.Listen(address: address, port: port); }
        });
        var server = builder.Build();

        server.Run(handler: channel.HandleAsync);
        try {
            await server.StartAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        } catch (Exception exception) when ((exception is IOException or SocketException)) {
            await server.DisposeAsync().ConfigureAwait(continueOnCapturedContext: false);
            throw new IOException(innerException: exception, message: exception.Message);
        }
        channel.m_server = server;
        return channel;
    }
    /// <summary>Returns the signed release a channel of a tree holds.</summary>
    /// <param name="root">The tree's root.</param>
    /// <param name="channel">The channel.</param>
    /// <returns>The release and its root key, or <see langword="null"/> when the channel holds none.</returns>
    public static (ReleaseManifest Manifest, ReleaseTrustAnchor Anchor)? Release(string root, string channel) {
        try {
            var manifest = JsonSerializer.Deserialize<ReleaseManifest>(options: DocumentJsonOptions.Shared, utf8Json: File.ReadAllBytes(path: Path.Combine(path1: root, path2: channel, path3: ChannelSubscription.ManifestFileName)));
            var anchor = ChannelSubscription.ParseAnchor(bytes: File.ReadAllBytes(path: Path.Combine(path1: root, path2: channel, path3: ChannelSubscription.TrustFileName)));

            return (((anchor is not null) && (manifest?.Schema == ReleaseManifest.CurrentSchema) && (manifest.Signature is not null)) ? (manifest, anchor) : null);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or JsonException)) {
            return null;
        }
    }
    /// <inheritdoc/>
    public async ValueTask DisposeAsync() {
        using var grace = new CancellationTokenSource(delay: TimeSpan.FromSeconds(seconds: 2));

        await m_server!.StopAsync(cancellationToken: grace.Token).ConfigureAwait(continueOnCapturedContext: false);
        await m_server.DisposeAsync().ConfigureAwait(continueOnCapturedContext: false);
    }

    // Every object's Content-Type is decided by the manifest that names it, never sniffed from its extensionless path,
    // collected once at startup from every channel manifest and every builds/*/manifest present under the tree.
    private void LoadContentTypes(string root) {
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
            m_contentTypes[PuckPaths.Slashed(path: manifest.WorldSchemaBundle.Path)] = manifest.WorldSchemaBundle.ContentType;
            foreach (var file in manifest.Engine.Files) { m_contentTypes[PuckPaths.Slashed(path: file.Path)] = file.ContentType; }
            foreach (var entry in manifest.Sources) { m_contentTypes[PuckPaths.Slashed(path: entry.Path)] = entry.ContentType; }
            foreach (var entry in manifest.Documents) { m_contentTypes[PuckPaths.Slashed(path: entry.Path)] = entry.ContentType; }
            foreach (var entry in manifest.Composed) { m_contentTypes[PuckPaths.Slashed(path: entry.Path)] = entry.ContentType; }
            foreach (var entry in manifest.Assets) { m_contentTypes[PuckPaths.Slashed(path: entry.Path)] = entry.ContentType; }
        }
    }
    private async Task HandleAsync(HttpContext context) {
        var request = context.Request;
        var response = context.Response;

        if (m_isDown) { context.Abort(); return; }
        response.Headers.AccessControlAllowOrigin = "*";
        response.Headers.AccessControlAllowMethods = "GET, HEAD, OPTIONS";
        if (HttpMethods.IsOptions(method: request.Method)) { response.StatusCode = StatusCodes.Status204NoContent; return; }
        if (!HttpMethods.IsGet(method: request.Method) && !HttpMethods.IsHead(method: request.Method)) { response.StatusCode = StatusCodes.Status405MethodNotAllowed; return; }

        var relative = (request.Path.Value ?? string.Empty).TrimStart(trimChar: '/');

        if ((relative.Length == 0) || relative.Contains(comparisonType: StringComparison.Ordinal, value: "..")) { response.StatusCode = StatusCodes.Status400BadRequest; return; }
        // Taking the network down ends every request under way, as it does on a real one.
        using var gone = m_connected.Token.Register(callback: context.Abort);

        var isObject = relative.StartsWith(comparisonType: StringComparison.Ordinal, value: "objects/");

        context.Features.Set<IHttpResponseBodyFeature>(instance: new StreamResponseBodyFeature(stream: new LineStream(inner: response.Body, isObject: isObject, line: this)));
        try {
            if (await TryDownloadAsync(context: context, relative: relative).ConfigureAwait(continueOnCapturedContext: false)) { return; }

            var path = m_roots.Select(selector: root => (Root: root, Path: Path.GetFullPath(path: Path.Combine(path1: root, path2: relative)))).FirstOrDefault(predicate: static candidate => (PuckPaths.IsWithin(path: candidate.Path, root: candidate.Root) && File.Exists(path: candidate.Path))).Path;

            if (path is null) { response.StatusCode = StatusCodes.Status404NotFound; return; }

            // A release replaces what stands at a channel's own paths; an object never changes.
            response.Headers.CacheControl = (isObject ? "public, max-age=31536000, immutable" : "max-age=60");
            if (DamagesLargest && isObject && (new FileInfo(fileName: path).Length >= 1_000_000L)) {
                var content = await File.ReadAllBytesAsync(cancellationToken: context.RequestAborted, path: path).ConfigureAwait(continueOnCapturedContext: false);

                content[^1] ^= 0xFF;
                await Results.Bytes(contents: content, contentType: "application/octet-stream", enableRangeProcessing: true).ExecuteAsync(httpContext: context).ConfigureAwait(continueOnCapturedContext: false);
                return;
            }
            await Results.File(
                contentType: (m_contentTypes.TryGetValue(key: PuckPaths.Slashed(path: relative), value: out var contentType) ? contentType : ((Path.GetFileName(path: path) == ChannelSubscription.ManifestFileName) ? "application/json" : "application/octet-stream")),
                enableRangeProcessing: true,
                path: path
            ).ExecuteAsync(httpContext: context).ConfigureAwait(continueOnCapturedContext: false);
        } catch (Exception exception) when ((exception is OperationCanceledException or ConnectionAbortedException or IOException)) {
            // The reader went away.
        }
    }
    // What a person downloads names the address they reached this server at, a relay's included, so it is written as it is
    // asked for.
    private async Task<bool> TryDownloadAsync(HttpContext context, string relative) {
        if (relative.Split(separator: '/') is not [var channel, var name]) { return false; }

        var (root, release) = m_roots.Select(selector: candidate => (candidate, Release(channel: channel, root: candidate))).FirstOrDefault(predicate: static found => (found.Item2 is not null));

        if (release is not { } held) { return false; }

        var response = context.Response;

        // The address is written into scripts, so it may hold nothing but an address.
        if (Uri.CheckHostName(name: context.Request.Host.Host.Trim('[', ']')) == UriHostNameType.Unknown) { return false; }

        var downloads = new ChannelDownloads(Address: $"http://{context.Request.Host.Value}", Anchor: held.Anchor, Manifest: held.Manifest);

        if (downloads.Write(name: ((name.Length == 0) ? ChannelDownloads.Page : name)) is { } download) {
            response.ContentType = download.ContentType;
            await response.WriteAsync(cancellationToken: context.RequestAborted, text: download.Text).ConfigureAwait(continueOnCapturedContext: false);
            return true;
        }
        if ((ChannelDownloads.RuntimeOf(name: name) is not { } rid) || (downloads.Installer(rid: rid) is not { } installer)) { return false; }

        var path = m_roots.Select(selector: candidate => ContentAddressedStore.ObjectPath(pin: ContentPin.Parse(text: installer.Hash), root: candidate)).First(predicate: File.Exists);
        var trailer = downloads.InstallerTrailer();

        response.ContentLength = (installer.Size + trailer.LongLength);
        response.ContentType = "application/octet-stream";
        if (HttpMethods.IsHead(method: context.Request.Method)) { return true; }
        await response.SendFileAsync(cancellationToken: context.RequestAborted, fileName: path).ConfigureAwait(continueOnCapturedContext: false);
        await response.Body.WriteAsync(buffer: trailer, cancellationToken: context.RequestAborted).ConfigureAwait(continueOnCapturedContext: false);
        return true;
    }
    // One line's capacity shared by every connection, as a home's is: each write takes its turn after the bytes before it.
    private TimeSpan Take(int bytes) {
        if (Megabits is not { } megabits) { return TimeSpan.Zero; }
        lock (m_gate) {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();

            m_free = (Math.Max(val1: m_free, val2: now) + ((bytes * System.Diagnostics.Stopwatch.Frequency) / ((megabits * 1_000_000L) / 8L)));
            return System.Diagnostics.Stopwatch.GetElapsedTime(endingTimestamp: m_free, startingTimestamp: now);
        }
    }

    private sealed class LineStream(Stream inner, ChannelServer line, bool isObject) : Stream {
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
                var turn = line.Take(bytes: piece.Length);

                if (turn > TimeSpan.Zero) { await Task.Delay(cancellationToken: cancellationToken, delay: turn).ConfigureAwait(continueOnCapturedContext: false); }
                await inner.WriteAsync(buffer: piece, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                _ = Interlocked.Add(location1: ref line.m_served, value: piece.Length);
                if (isObject) { _ = Interlocked.Add(location1: ref line.m_objectBytes, value: piece.Length); }
                buffer = buffer[piece.Length..];
            }
        }
    }
}
