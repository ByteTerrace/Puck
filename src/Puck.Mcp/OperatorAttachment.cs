using System.Collections.Concurrent;
using System.Globalization;

using Puck.Hosting;
using Puck.Networking;

namespace Puck.Mcp;

/// <summary>
/// The Operator adapter's World attachments, opened on demand. A call that names no World runs on the current
/// attachment: the pinned capability file's World, or, when <paramref name="target"/> is a directory, the newest
/// running World there that answers, kept until its attachment closes. A call that names a World runs on exactly that
/// World's own attachment, opened when there is none, and never falls back to another; naming a World does not change
/// the current one. A closed attachment is dropped, and the next call attaches again; the call that found it closed is
/// reported, never replayed. Every attachment it opens runs its connect, handshake and call deadlines on
/// <paramref name="clock"/>. Each World's attachment is one ordered lane: work on it runs one at a time in the order it
/// arrived, and work on one World never waits behind another World's.
/// </summary>
internal sealed class OperatorAttachment(string target, TimeProvider clock) : IDisposable {
    private const string CapabilityPattern = "puck-control-*.json";

    // One World's attachment and the operation that holds it, which work queued behind it names.
    private sealed class Lane {
        public readonly SemaphoreSlim Gate = new(initialCount: 1, maxCount: 1);
        public volatile string? Holder;
    }

    private readonly ConcurrentDictionary<string, LocalControlClient> m_clients = new(comparer: StringComparer.Ordinal);
    [SideTable(reason: "attaches each attachment's ordered lane, which no code derives from the attachment")]
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<LocalControlClient, Lane> m_lanes = [];
    // Guards attaching and discovery, never a call's work.
    private readonly SemaphoreSlim m_gate = new(initialCount: 1, maxCount: 1);

    private volatile string? m_current;
    private bool m_disposed;

    /// <summary>Gets whether the adapter follows a directory of attachment files rather than one pinned World.</summary>
    public bool Follows => Directory.Exists(path: target);
    /// <summary>Gets the capability file or directory the adapter attaches through.</summary>
    public string Target => target;

    /// <summary>Closes every attachment. Does not stop any World.</summary>
    public void Dispose() {
        m_disposed = true;
        m_current = null;
        foreach (var id in m_clients.Keys) {
            if (m_clients.TryRemove(key: id, value: out var client)) {
                client.Dispose();
            }
        }
    }
    /// <summary>Lists the running Worlds that publish an Operator attachment file this adapter can address: every live
    /// one in the directory it follows, or the one it is pinned to. A file whose host process is gone is left out.
    /// Never waits for a call in flight.</summary>
    /// <returns>Each World with whether it is the current one, newest first.</returns>
    public IReadOnlyList<(LocalEndpointInfo Info, bool Current)> List() {
        var current = m_current;

        return [.. Discover().Select(selector: entry => (entry.Info, (string.Equals(a: entry.Info.Id, b: current, comparisonType: StringComparison.Ordinal) && m_clients.TryGetValue(key: entry.Info.Id, value: out var client) && !client.IsClosed)))];
    }
    /// <summary>Lists the running Worlds no call from this adapter can reach, because they speak another control revision
    /// (<see cref="LocalEndpointCapability.Revision"/>): each was built from other sources than this adapter.</summary>
    /// <returns>Each World with why it cannot be reached, newest first.</returns>
    public IReadOnlyList<(LocalEndpointInfo Info, string Why)> Foreign() => [.. Published()
        .Where(predicate: static entry => (entry.Revision != LocalEndpointCapability.Revision))
        .Select(selector: static entry => (entry.Info, $"World {entry.Info.Id} (process {entry.Info.ProcessId}) speaks control revision {entry.Revision} and this adapter speaks {LocalEndpointCapability.Revision}: it was built from other sources. Operate it with puck mcp operator in the checkout it was built from, or bring that checkout to this adapter's sources and start it again."))];
    /// <summary>Runs one call on a live attachment, opening one when there is none or the host has hung up, in that
    /// World's lane.</summary>
    /// <param name="world">The World the call names, by attachment id or process id; <see langword="null"/> runs it on
    /// the current attachment.</param>
    /// <param name="call">The operation to run on the attachment.</param>
    /// <param name="refuse">Builds the result when the World cannot be attached; nothing is dispatched.</param>
    /// <param name="cancellationToken">Cancels waiting, attaching and the call.</param>
    /// <returns>The call's result, or the refusal.</returns>
    public async Task<TResult> RunAsync<TResult>(string? world, Func<LocalControlClient, CancellationToken, Task<TResult>> call, Func<string, TResult> refuse, CancellationToken cancellationToken) {
        var (client, refusal) = await ResolveAsync(cancellationToken: cancellationToken, world: world).ConfigureAwait(continueOnCapturedContext: false);

        return ((client is null)
            ? refuse(refusal!)
            : await RunOnAsync(call: call, cancellationToken: cancellationToken, client: client).ConfigureAwait(continueOnCapturedContext: false));
    }
    /// <summary>Finds the attachment a call reaches, opening it when there is none or the host has hung up; nothing is
    /// dispatched.</summary>
    /// <param name="world">The World the call names, or <see langword="null"/> for the current one.</param>
    /// <param name="cancellationToken">Cancels attaching.</param>
    /// <returns>The attachment, or why there is none.</returns>
    public async Task<(LocalControlClient? Client, string? Refusal)> ResolveAsync(string? world, CancellationToken cancellationToken) {
        await m_gate.WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

        try {
            return await AttachAsync(world: world, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        } finally {
            m_gate.Release();
        }
    }
    /// <summary>Runs one call on an attachment once the work ahead of it in that World's lane has ended.</summary>
    /// <param name="client">The attachment.</param>
    /// <param name="call">The work.</param>
    /// <param name="cancellationToken">Cancels waiting for the lane and the work.</param>
    /// <param name="holder">The operation the work is, which work queued behind it names, or <see langword="null"/>.</param>
    /// <param name="queued">Told the operation ahead (or <see langword="null"/> for unnamed work) when the work must
    /// wait for the lane.</param>
    /// <returns>The work's result.</returns>
    public async Task<TResult> RunOnAsync<TResult>(LocalControlClient client, Func<LocalControlClient, CancellationToken, Task<TResult>> call, CancellationToken cancellationToken, string? holder = null, Action<string?>? queued = null) {
        var lane = m_lanes.GetValue(key: client, createValueCallback: static _ => new Lane());

        if (!await lane.Gate.WaitAsync(millisecondsTimeout: 0, cancellationToken: CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false)) {
            queued?.Invoke(obj: lane.Holder);
            await lane.Gate.WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        }
        lane.Holder = holder;
        try {
            return await call(client, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        } finally {
            lane.Holder = null;
            lane.Gate.Release();
            if (client.IsClosed) {
                Forget(client: client);
            }
        }
    }
    /// <summary>Asks a World what an operation came to, on a connection of its own: the one that ran the operation has
    /// closed, and another operation may hold the World's lane.</summary>
    /// <param name="attachmentId">The World the operation reached.</param>
    /// <param name="key">The operation's id.</param>
    /// <param name="patience">How long the World may wait for the operation's last line to settle before it answers
    /// what it knows.</param>
    /// <param name="cancellationToken">Cancels asking.</param>
    /// <returns>What the World answered, whose status is <c>unknown</c> while it cannot tell, or
    /// <see langword="null"/> when no such World runs or it did not answer.</returns>
    public async Task<ControlResponse?> OutcomeAsync(string attachmentId, string key, TimeSpan patience, CancellationToken cancellationToken) {
        var (path, info) = Discover().FirstOrDefault(predicate: entry => string.Equals(a: entry.Info.Id, b: attachmentId, comparisonType: StringComparison.Ordinal));

        if (info is null) { return null; }
        try {
            using var client = await LocalControlClient.ConnectAsync(attachmentPath: path, cancellationToken: cancellationToken, clock: clock).ConfigureAwait(continueOnCapturedContext: false);

            return await client.ExecuteAsync(cancellationToken: cancellationToken, command: null, key: key, operation: "outcome",
                timeoutMilliseconds: ((patience > TimeSpan.FromMilliseconds(value: ControlLimits.TimeoutMilliseconds))
                    ? Timeout.Infinite
                    : (int)Math.Max(val1: patience.TotalMilliseconds, val2: 250d))).ConfigureAwait(continueOnCapturedContext: false);
        } catch (Exception error) when (IsAttachFailure(cancellationToken: cancellationToken, error: error)) {
            return null;
        }
    }

    private static bool IsAttachFailure(Exception error, CancellationToken cancellationToken) =>
        ((error is IOException or InvalidDataException or UnauthorizedAccessException or System.Net.Sockets.SocketException or System.Text.Json.JsonException) ||
        ((error is OperationCanceledException) && !cancellationToken.IsCancellationRequested));
    private static bool Names(LocalEndpointInfo info, string world) =>
        (string.Equals(a: info.Id, b: world, comparisonType: StringComparison.OrdinalIgnoreCase) ||
        (int.TryParse(s: world, style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var processId) && (processId == info.ProcessId)));

    // The running Worlds an attachment can be opened to.
    private IEnumerable<(string Path, LocalEndpointInfo Info)> Discover() => Published()
        .Where(predicate: static entry => (entry.Revision == LocalEndpointCapability.Revision))
        .Select(selector: static entry => (entry.Path, entry.Info));
    // Every running World that publishes an attachment file, with the control revision it speaks, newest first. A
    // descriptor whose host process is gone, or that cannot be read, is never offered; a World that exited without
    // removing its file would otherwise be tried on every call.
    private IEnumerable<(string Path, LocalEndpointInfo Info, int Revision)> Published() {
        var files = (Directory.Exists(path: target)
            ? Directory.GetFiles(path: target, searchPattern: CapabilityPattern)
                .Select(selector: static path => new FileInfo(fileName: path))
                .OrderByDescending(keySelector: static file => file.LastWriteTimeUtc)
                .ThenBy(keySelector: static file => file.FullName, comparer: StringComparer.Ordinal)
                .Select(selector: static file => file.FullName)
            : new[] { target });

        foreach (var file in files) {
            LocalEndpointInfo? info = null;
            var revision = LocalEndpointCapability.Revision;

            try {
                info = LocalEndpointCapability.ReadDescriptor(path: file).Info;
            } catch (LocalEndpointRevisionException other) {
                info = other.Info;
                revision = other.Recorded;
            } catch (Exception error) when ((error is UnauthorizedAccessException or IOException or InvalidDataException or System.Text.Json.JsonException)) { }

            if (info?.IsHostRunning() == true) {
                yield return (file, info, revision);
            }
        }
    }
    private void Forget(LocalControlClient client) {
        _ = m_clients.TryRemove(item: new KeyValuePair<string, LocalControlClient>(key: client.Endpoint.Id, value: client));
        _ = Interlocked.CompareExchange(comparand: client.Endpoint.Id, location1: ref m_current, value: null);
    }
    private async Task<LocalControlClient> OpenAsync(string path, CancellationToken cancellationToken) {
        var client = await LocalControlClient.ConnectAsync(
            attachmentPath: path,
            cancellationToken: cancellationToken,
            clock: clock
        ).ConfigureAwait(continueOnCapturedContext: false);

        m_clients[client.Endpoint.Id] = client;

        return client;
    }
    private async Task<(LocalControlClient? Client, string? Refusal)> AttachAsync(string? world, CancellationToken cancellationToken) {
        ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);

        foreach (var open in m_clients.Values) {
            if (open.CloseIfHostGone()) {
                Forget(client: open);
            }
        }

        var pinned = !Directory.Exists(path: target);

        if (world is not null) {
            return await AttachNamedAsync(world: world, pinned: pinned, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        }
        if ((m_current is { } currentId) && m_clients.TryGetValue(key: currentId, value: out var current)) {
            return (current, null);
        }

        if (pinned) {
            try {
                var client = await OpenAsync(path: target, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

                m_current = client.Endpoint.Id;

                return (client, null);
            } catch (Exception error) when (IsAttachFailure(cancellationToken: cancellationToken, error: error)) {
                return (null, $"No World is attached at {target} ({error.Message.TrimEnd('.')}). Run `world.control start` in that World, or run the adapter without --attach to follow the newest World.");
            }
        }

        foreach (var (path, _) in Discover()) {
            try {
                var client = await OpenAsync(path: path, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

                m_current = client.Endpoint.Id;

                return (client, null);
            } catch (Exception error) when (IsAttachFailure(cancellationToken: cancellationToken, error: error)) { }
        }

        return (null, $"No running World accepts an Operator attachment (searched {Path.Combine(path1: target, path2: CapabilityPattern)}). Start World and run `world.control start`; the next call attaches.{((Foreign() is { Count: > 0 } foreign) ? $" Not offered: {string.Join(separator: ' ', values: foreign.Select(selector: static entry => entry.Why))}" : "")}");
    }
    private async Task<(LocalControlClient? Client, string? Refusal)> AttachNamedAsync(string world, bool pinned, CancellationToken cancellationToken) {
        var running = Discover().Where(predicate: entry => Names(info: entry.Info, world: world)).ToArray();

        if (running.Length == 0) {
            if (Foreign().FirstOrDefault(predicate: entry => Names(info: entry.Info, world: world)).Why is { } why) {
                return (null, $"{why} Nothing was dispatched and no other World was tried.");
            }
            var scope = (pinned
                ? $" This adapter is pinned to {target} by --attach and serves no other World."
                : "");

            return (null, $"No running World matches '{world}'; nothing was dispatched and no other World was tried. puck_worlds lists the Worlds that accept an Operator attachment.{scope}");
        }
        if (running.Length > 1) {
            return (null, $"'{world}' matches {running.Length} running Worlds (attachment ids {string.Join(separator: ", ", values: running.Select(selector: entry => entry.Info.Id))}); name one by attachment id. Nothing was dispatched.");
        }

        var (path, info) = running[0];

        if (m_clients.TryGetValue(key: info.Id, value: out var open)) {
            return (open, null);
        }

        try {
            return (await OpenAsync(path: path, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false), null);
        } catch (Exception error) when (IsAttachFailure(cancellationToken: cancellationToken, error: error)) {
            return (null, $"World {info.Id} (process {info.ProcessId}) did not accept an Operator attachment ({error.Message}); nothing was dispatched and no other World was tried.");
        }
    }
}
