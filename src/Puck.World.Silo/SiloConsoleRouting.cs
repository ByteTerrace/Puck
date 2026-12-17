using System.Collections.Concurrent;
using Puck.Commands;
using Puck.Hosting;
using Puck.World.Server;

namespace Puck.World.Silo;

/// <summary>
/// The silo's per-grain console routing table: which admitted row's <see cref="TextCommandSession"/> a tagged
/// <c>@&lt;key&gt; line</c> enqueues into, which row an untagged line defaults to (<c>silo.use</c>), and the
/// slot-&gt;world-id map <see cref="SiloConsoleAuthority"/> resolves a dispatched command's row through. Rows are
/// registered and unregistered on the tick thread (the silo's activation mailbox, where <see cref="WorldSiloHost"/>
/// admits/retires a row); <see cref="SiloStdinRouter"/> reads it from its own dedicated reader thread, so the row
/// table is a <see cref="ConcurrentDictionary{TKey,TValue}"/> and the <c>silo.use</c> default is stored behind
/// <see cref="Volatile"/>.
/// </summary>
public sealed class SiloConsoleRouting {
    // Restores the prior ambient scope on Dispose rather than always clearing to null, so a verb whose own handler
    // synchronously reaches another row (a co-silo peer call under Register's session) nests correctly.
    private readonly struct RowNarrationScope : IDisposable {
        private readonly string? m_previous;

        public RowNarrationScope(string worldId) {
            m_previous = WorldNarrationScope.Current;
            WorldNarrationScope.Current = worldId;
        }

        public void Dispose() => WorldNarrationScope.Current = m_previous;
    }
    private sealed record RowRoute(int Slot, TextCommandSession Session) {
        internal readonly Lock Gate = new();
        internal readonly HashSet<RowControlSession> Controls = [];
        internal readonly CancellationTokenSource Lifetime = new();

        internal bool Retired;
    }
    private sealed class RowControlSession(RowRoute route, ConsoleControlSession session, Action? closed) : IControlSession {
        private int m_closed;

        public IControlOutcome? Outcome => session.Outcome;

        public void Dispose() {
            if (Interlocked.Exchange(
                location1: ref m_closed,
                value: 1
            ) != 0) { return; }
            lock (route.Gate) { route.Controls.Remove(item: this); }
            session.Dispose();
            closed?.Invoke();
        }
        public Task<ControlResponse> ExecuteAsync(ControlRequest request, CancellationToken cancellationToken) => session.ExecuteAsync(
            cancellationToken: cancellationToken,
            request: request
        );
    }

    private readonly ConcurrentDictionary<int, string> m_bySlot = new();
    private readonly ConcurrentDictionary<string, RowRoute> m_byWorldId = new(comparer: StringComparer.Ordinal);

    private readonly Func<TextCommandSource> m_source;
    private readonly SiloConsoleTagging m_tagging;

    private string? m_defaultWorldId;
    private int m_nextSlot;

    /// <summary>Initializes the routing table over the silo's shared command source. Slot 0 is reserved for the
    /// administrative <c>silo.*</c> session, so per-row slots start at 1.</summary>
    /// <param name="source">Resolves the shared text command source every session (administrative and per-row) is
    /// created against — resolved at the first <see cref="Register"/>, never at construction: the source's command
    /// registry holds modules that resolve the silo host, which holds this routing table, so an eager dependency
    /// here is a container cycle.</param>
    /// <param name="tagging">Where every session's result — administrative and per-row alike — is written.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public SiloConsoleRouting(Func<TextCommandSource> source, SiloConsoleTagging tagging) {
        ArgumentNullException.ThrowIfNull(argument: source);
        ArgumentNullException.ThrowIfNull(argument: tagging);

        m_source = source;
        m_tagging = tagging;
    }

    /// <summary>Gets the world id <c>silo.use</c> last selected for untagged lines, or <see langword="null"/> when
    /// none has been selected.</summary>
    public string? DefaultWorldId => Volatile.Read(location: ref m_defaultWorldId);

    /// <summary>Creates independent Console ingress for a currently admitted row. Retirement closes every attached session.</summary>
    /// <param name="worldId">The exact configured row, never the mutable stdin default.</param>
    /// <param name="principal">The admitted acting identity; omitted only for trusted local Console ingress.</param>
    /// <param name="authorize">A live command authorization check on the command pump.</param>
    /// <param name="closed">Releases the host's admission when this session closes.</param>
    /// <returns>An independently ordered session owned by the caller.</returns>
    /// <exception cref="InvalidOperationException">The row is unavailable or already retired.</exception>
    public IControlSession CreateControlSession(string worldId, Principal? principal = null, Func<CommandMetadata, bool>? authorize = null, Action? closed = null) {
        if (!m_byWorldId.TryGetValue(
            key: worldId,
            value: out var route
        )) { throw new InvalidOperationException(message: "The configured World row is not admitted."); }
        lock (route.Gate) {
            if (route.Retired) { throw new InvalidOperationException(message: "The configured World row has retired."); }
            var session = new RowControlSession(
                route,
                new ConsoleControlSession(
                    m_source(),
                    _ => throw new NotSupportedException(message: "The headless silo has no framebuffer."),
                    route.Slot,
                    () => new RowNarrationScope(worldId: worldId),
                    principal,
                    authorize
                ),
                closed
            );

            route.Controls.Add(item: session);
            return session;
        }
    }
    /// <summary>Reads the registered command vocabulary under the host's disclosure policy.</summary>
    /// <param name="include">Metadata filter evaluated on the command pump.</param>
    /// <returns>Names and descriptions of selected commands.</returns>
    public string DescribeCommands(Func<CommandMetadata, bool> include) => m_source().DescribeCommands(include: include);
    /// <summary>Runs a trusted host lifecycle operation on the ordinary command pump.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="worldId">The row whose retirement cancels the operation.</param>
    /// <param name="operation">The operation; never supplied by command text.</param>
    /// <param name="cancellationToken">Cancels queued work before it can execute.</param>
    /// <returns>The operation's result.</returns>
    public async ValueTask<T> InvokeAsync<T>(string worldId, Func<T> operation, CancellationToken cancellationToken) {
        if (!m_byWorldId.TryGetValue(
            key: worldId,
            value: out var route
        )) { throw new InvalidOperationException(message: "World unavailable."); }
        CancellationTokenSource lifetime;

        lock (route.Gate) {
            if (route.Retired) { throw new InvalidOperationException(message: "World retired."); }
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(
                token1: cancellationToken,
                token2: route.Lifetime.Token
            );
        }
        using var stopped = lifetime;
        using var session = m_source().CreateSession(Principal.Console);

        return await session.InvokeAsync(
            operation,
            lifetime.Token
        ).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Registers a freshly admitted row's own tagged console session, tagging every result it produces
    /// with <c>[&lt;worldId&gt;] </c> ahead of the shared output writer's own <c>Console.Out</c>/<c>Console.Error</c>
    /// routing.</summary>
    /// <param name="worldId">The row's registry name.</param>
    /// <returns>The row's own text session — the caller enqueues nothing through it directly; it exists so the
    /// registry submits lines under this row's stamped identity and slot.</returns>
    public TextCommandSession Register(string worldId) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: worldId);

        var slot = Interlocked.Increment(location: ref m_nextSlot);
        var session = m_source().CreateSession(
            onResult: (_, result) => m_tagging.WriteTagged(
                result: result,
                tag: worldId
            ),
            principal: Principal.Console,
            scope: () => new RowNarrationScope(worldId: worldId),
            slot: slot
        );

        m_byWorldId[worldId] = new RowRoute(
            Session: session,
            Slot: slot
        );
        m_bySlot[slot] = worldId;

        return session;
    }
    /// <summary>Sets the world id untagged lines route to, or clears it. <c>silo.use</c>'s one write.</summary>
    /// <param name="worldId">The world id to select, or <see langword="null"/> to clear the selection.</param>
    public void SetDefault(string? worldId) => Volatile.Write(
        location: ref m_defaultWorldId,
        value: worldId
    );
    /// <summary>Queues a line on an admitted row. Retirement racing the reader is a refusal, not a reader-thread
    /// exception; already injected simulation work retains its existing completion semantics.</summary>
    /// <param name="worldId">The addressed row's registry name.</param>
    /// <param name="line">The command line.</param>
    /// <returns>Whether the line was queued before the session closed. This is not a dispatch receipt.</returns>
    /// <exception cref="ArgumentNullException">The world id or line is null.</exception>
    public bool TryEnqueue(string worldId, string line) {
        ArgumentNullException.ThrowIfNull(line);
        if (!TryGetSession(
            session: out var session,
            worldId: worldId
        )) {
            return false;
        }
        try {
            session.Enqueue(line: line);
            return true;
        } catch (ObjectDisposedException) {
            return false;
        }
    }
    /// <summary>Resolves a currently registered row's own session by world id. Background text readers use
    /// <see cref="TryEnqueue"/> to handle retirement between lookup and enqueue.</summary>
    /// <param name="worldId">The row's registry name.</param>
    /// <param name="session">The row's own session, on success.</param>
    /// <returns><see langword="true"/> when the world id is currently registered (its row is admitted).</returns>
    public bool TryGetSession(string worldId, out TextCommandSession session) {
        if (m_byWorldId.TryGetValue(
            key: worldId,
            value: out var route
        )) {
            session = route.Session;

            return true;
        }

        session = null!;

        return false;
    }
    /// <summary>Resolves the world id bound to a dispatched command's slot — <see cref="SiloConsoleAuthority"/>'s
    /// one read.</summary>
    /// <param name="slot">The invocation's <c>CommandContext.Slot</c>.</param>
    /// <param name="worldId">The bound world id, on success.</param>
    /// <returns><see langword="true"/> when the slot names a currently registered row.</returns>
    public bool TryResolveWorldId(int slot, out string worldId) => m_bySlot.TryGetValue(
        key: slot,
        value: out worldId!
    );
    /// <summary>Retires a row's console session — called from the same tick-thread mailbox action that removes the
    /// row itself. Closes ingress and refuses work still queued, including operations held behind a wait.</summary>
    /// <param name="worldId">The row's registry name.</param>
    public void Unregister(string worldId) {
        if (m_byWorldId.TryRemove(
            key: worldId,
            value: out var route
        )) {
            RowControlSession[] controls;

            lock (route.Gate) { route.Retired = true; controls = [.. route.Controls]; route.Controls.Clear(); }
            route.Lifetime.Cancel();
            route.Lifetime.Dispose();
            foreach (var control in controls) { control.Dispose(); }
            route.Session.Dispose();
            m_bySlot.TryRemove(
                key: route.Slot,
                value: out _
            );
        }

        if (string.Equals(
            a: DefaultWorldId,
            b: worldId,
            comparisonType: StringComparison.Ordinal
        )) {
            SetDefault(worldId: null);
        }
    }
}
