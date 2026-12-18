using System.Net;
using System.Net.Http.Headers;
using Puck.Abstractions;
using Puck.Assets;

namespace Puck.Launcher.Release;

/// <summary>
/// A release source backed by anonymous HTTP GET against a release channel's public address. Layout mirrors
/// <see cref="DirectoryReleaseSource"/>'s directory tree over HTTP: <c>&lt;baseUri&gt;/&lt;channel&gt;/manifest.json</c> and
/// <c>&lt;baseUri&gt;/objects/sha256/&lt;hex[0..2]&gt;/&lt;hex64&gt;</c>. Genuinely distinct from <c>Puck.Storage</c> (a
/// credentialed provider store, per-user containers) and <c>Puck.Assets.IAssetSource</c> (synchronous, path-addressed, no
/// network) — a release is anonymous, cached, public-content data.
/// <para>A download is bounded by how long it stands still, never by how long it takes: a release is hundreds of megabytes
/// and a player's line may be slow. A connection that breaks (a lost signal, a machine that slept) is opened again and
/// goes on from the byte it reached.</para>
/// </summary>
/// <param name="httpClient">The client to issue requests through. The caller owns its lifetime.</param>
/// <param name="baseUri">The release channel tree's base URI (no trailing slash required).</param>
/// <param name="patience">How long a download may go without a byte before it is given up; <see langword="null"/> is
/// <see cref="DefaultPatience"/>.</param>
/// <param name="timeProvider">The clock the waits run on; <see langword="null"/> is the system's.</param>
public sealed class HttpReleaseSource(HttpClient httpClient, Uri baseUri, TimeSpan? patience = null, TimeProvider? timeProvider = null) : IReleaseSource {
    /// <summary>How long a download may go without a byte when the caller names no patience: long enough for Wi-Fi to come
    /// back after a machine wakes.</summary>
    public static readonly TimeSpan DefaultPatience = TimeSpan.FromMinutes(minutes: 3);

    // A connection that delivers nothing for this long is abandoned and opened again.
    private static readonly TimeSpan Stall = TimeSpan.FromSeconds(seconds: 30);
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(seconds: 15);

    private readonly Uri m_baseUri = new(uriString: (baseUri.OriginalString.TrimEnd(trimChar: '/') + "/"));
    private readonly HttpClient m_httpClient = httpClient;
    private readonly TimeSpan m_patience = (patience ?? DefaultPatience);
    private readonly TimeProvider m_time = (timeProvider ?? TimeProvider.System);

    /// <summary>Gets the process's one client for release sources, created on first use and never disposed: connections
    /// are pooled and recycled every few minutes so a long-running process follows a channel host's DNS changes. It carries
    /// no timeout of its own, since this source ends a request that stands still.</summary>
    public static HttpClient SharedClient => LazyShared.Value;

    private static readonly Lazy<HttpClient> LazyShared = new(valueFactory: static () => new HttpClient(handler: new SocketsHttpHandler {
        ConnectTimeout = Stall,
        PooledConnectionLifetime = TimeSpan.FromMinutes(minutes: 5),
    }) { Timeout = Timeout.InfiniteTimeSpan });

    private enum Progress { Done, Refused, Broken }

    private static bool IsTransient(HttpStatusCode status) => ((((int)status) >= 500) || (status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests));
    private static bool IsTransport(Exception exception, CancellationToken caller) => ((exception is HttpRequestException or IOException) || ((exception is OperationCanceledException) && !caller.IsCancellationRequested));
    // One request for what is still missing. The stall deadline starts again at every read that delivers a byte.
    private async Task<Progress> FetchAsync(Uri uri, Stream destination, long start, long length, CancellationToken cancellationToken) {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token: cancellationToken);
        using var stall = m_time.CreateTimer(callback: static state => ((CancellationTokenSource)state!).Cancel(), dueTime: Stall, period: Timeout.InfiniteTimeSpan, state: deadline);
        using var request = new HttpRequestMessage(method: HttpMethod.Get, requestUri: uri);
        var reached = (destination.Position - start);

        if (reached > 0) { request.Headers.Range = new RangeHeaderValue(from: reached, to: null); }
        using var response = await m_httpClient.SendAsync(cancellationToken: deadline.Token, completionOption: HttpCompletionOption.ResponseHeadersRead, request: request).ConfigureAwait(continueOnCapturedContext: false);

        if (!response.IsSuccessStatusCode) { return (IsTransient(status: response.StatusCode) ? Progress.Broken : Progress.Refused); }
        if (response.StatusCode != HttpStatusCode.PartialContent) {
            // The whole file again: a host that serves no ranges, or the first request.
            if (reached > 0) { destination.Position = start; destination.SetLength(value: start); reached = 0; }
        } else if (response.Content.Headers.ContentRange?.From != reached) { return Progress.Refused; }
        if ((response.Content.Headers.ContentLength is { } declared) && (declared != (length - reached))) { return Progress.Refused; }

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken: deadline.Token).ConfigureAwait(continueOnCapturedContext: false);
        var buffer = new byte[81920];

        while (true) {
            // One byte past the signed length tells a whole body from the start of a longer one.
            var count = (int)Math.Min(val1: buffer.Length, val2: ((length - reached) + 1));
            var read = await body.ReadAsync(buffer: buffer.AsMemory(length: count, start: 0), cancellationToken: deadline.Token).ConfigureAwait(continueOnCapturedContext: false);

            if (read == 0) { return ((reached == length) ? Progress.Done : Progress.Broken); }
            if (read > (length - reached)) { return Progress.Refused; }
            await destination.WriteAsync(buffer: buffer.AsMemory(length: read, start: 0), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            reached += read;
            _ = stall.Change(dueTime: Stall, period: Timeout.InfiniteTimeSpan);
        }
    }

    /// <inheritdoc/>
    public async Task<bool> TryGetFileAsync(ContentPin pin, Stream destination, long length, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(argument: destination);
        ArgumentOutOfRangeException.ThrowIfNegative(value: length);
        var uri = new Uri(
            baseUri: m_baseUri,
            relativeUri: ContentAddressedStore.ObjectRelativePath(pin: pin)
        );
        var start = destination.Position;
        var furthest = start;
        var pause = TimeSpan.FromMilliseconds(milliseconds: 250);
        var still = TimeSpan.Zero;

        while (true) {
            var began = m_time.GetTimestamp();

            try {
                switch (await FetchAsync(cancellationToken: cancellationToken, destination: destination, length: length, start: start, uri: uri).ConfigureAwait(continueOnCapturedContext: false)) {
                    case Progress.Done: return true;
                    case Progress.Refused: return false;
                }
            } catch (Exception exception) when (IsTransport(caller: cancellationToken, exception: exception)) { }
            if (destination.Position > furthest) {
                furthest = destination.Position;
                pause = TimeSpan.FromMilliseconds(milliseconds: 250);
                still = TimeSpan.Zero;
            }
            // One attempt counts for what it can take at most, so the hours a machine slept through an attempt are not held
            // against a download that is about to go on.
            still += (TimeSpan.FromTicks(value: Math.Min(val1: m_time.GetElapsedTime(startingTimestamp: began).Ticks, val2: Stall.Ticks)) + pause);
            if (still >= m_patience) { return false; }
            await Task.Delay(cancellationToken: cancellationToken, delay: pause, timeProvider: m_time).ConfigureAwait(continueOnCapturedContext: false);
            pause = TimeSpan.FromTicks(value: Math.Min(val1: (pause.Ticks * 2), val2: LongestPause.Ticks));
        }
    }
    /// <inheritdoc/>
    public async Task<ReleaseSourceResult> TryGetLatestManifestAsync(string channel, CancellationToken cancellationToken) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: channel);
        using var deadline = new OperationDeadline(caller: cancellationToken, timeProvider: m_time, timeout: Stall);
        cancellationToken = deadline.Token;

        var manifestUri = new Uri(
            baseUri: m_baseUri,
            relativeUri: $"{channel}/{ChannelSubscription.ManifestFileName}"
        );

        try {
            using var response = await m_httpClient.GetAsync(
                completionOption: HttpCompletionOption.ResponseHeadersRead,
                cancellationToken: cancellationToken,
                requestUri: manifestUri
            ).ConfigureAwait(continueOnCapturedContext: false);

            if (response.StatusCode == HttpStatusCode.NotFound) {
                return new ReleaseSourceResult(
                    Found: false,
                    ManifestBytes: [],
                    RefusalReason: $"no manifest published at '{manifestUri}'"
                );
            }

            if (!response.IsSuccessStatusCode) {
                return new ReleaseSourceResult(
                    Found: false,
                    ManifestBytes: [],
                    RefusalReason: $"'{manifestUri}' returned {((int)response.StatusCode)} {response.StatusCode}"
                );
            }

            if (response.Content.Headers.ContentLength > ReleaseSourceReader.MaximumManifestBytes) {
                return new ReleaseSourceResult(Found: false, ManifestBytes: [], RefusalReason: "release manifest exceeds the byte limit");
            }

            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            using var buffer = new MemoryStream();

            if (await ReleaseSourceReader.CopyBoundedAsync(source: body, destination: buffer,
                maximumBytes: ReleaseSourceReader.MaximumManifestBytes, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false) is null) {
                return new ReleaseSourceResult(Found: false, ManifestBytes: [], RefusalReason: "release manifest exceeds the byte limit");
            }

            return new ReleaseSourceResult(
                Found: true,
                ManifestBytes: buffer.ToArray(),
                RefusalReason: null
            );
        } catch (Exception exception) when ((exception is HttpRequestException or IOException) || ((exception is OperationCanceledException) && deadline.IsExpired)) {
            return new ReleaseSourceResult(
                Found: false,
                ManifestBytes: [],
                RefusalReason: $"transport error reaching '{manifestUri}': {exception.Message}"
            );
        }
    }
}
