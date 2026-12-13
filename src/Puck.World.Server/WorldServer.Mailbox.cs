using System.Threading.Channels;

namespace Puck.World.Server;

public sealed partial class WorldServer {
    private readonly Channel<Action> m_pending = Channel.CreateUnbounded<Action>();

    // Marshals one unit of work onto the tick thread via DrainPending and awaits its result — the one hand-off point
    // between a connection's background read loop and the single-threaded server.
    internal Task<T> RunOnTickThreadAsync<T>(Func<T> work, CancellationToken ct = default) {
        var tcs = new TaskCompletionSource<T>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        if (!m_pending.Writer.TryWrite(item: () => {
            // A canceled queue item must never execute later: the caller has already released its socket/handshake
            // slot, so committing admission here would create a population body with no connection to own it.
            if (ct.IsCancellationRequested) {
                tcs.TrySetCanceled(cancellationToken: ct);

                return;
            }

            try {
                tcs.TrySetResult(result: ExecuteAuthorityOperation(work));
            } catch (Exception ex) {
                tcs.TrySetException(exception: ex);
            }
        })) { tcs.TrySetException(new ObjectDisposedException(nameof(WorldServer))); }

        // WaitAsync releases the caller promptly even when the tick queue is not draining. The guard above is the
        // other half of the contract: it prevents that still-enqueued work from taking effect if draining resumes.
        return (ct.CanBeCanceled
            ? tcs.Task.WaitAsync(cancellationToken: ct)
            : tcs.Task
        );
    }
    // Posts one unit of work to the tick thread's next drain for a caller that does not wait on this thread: an input
    // handed on and never answered, as a socket's published intent batch is, or a request whose caller awaits the answer
    // the work gives (a routed submission's completion, a route question's), resolved there. It runs under the authority
    // gate at the tick boundary, in the order posted, never inside a tick, so a poster on another authority's tick
    // thread never enters this gate while a tick of it is prepared or held. False when the mailbox no longer admits work
    // (the activation stopped or froze for retirement), and nothing runs; work the freeze's or stop's own drain reaches
    // finds the authority retiring and runs `retiring` in its place, under the same gate, or nothing, as input to a
    // retiring authority is dropped. A poster whose caller awaits an answer names what answers it there, so every
    // accepted post is answered.
    internal bool TryPostToTickThread(Action work, Action? retiring = null) {
        ArgumentNullException.ThrowIfNull(argument: work);

        return m_pending.Writer.TryWrite(item: () => {
            using (EnterAtTickBoundary()) {
                if (!m_authorityRetiring) { work(); } else { retiring?.Invoke(); }
            }
        });
    }
    internal void DrainMailbox() {
        using var prepare = PrepareArrivals();
        // A crossing record the log has answered settles here, at the tick boundary, before any reply that may wait on it;
        // a retiring activation drains here too, so the settle takes the gate itself.
        using (EnterAtTickBoundary()) {
            SettleCrossingIfAnswered();
        }
        // Replies arriving during this drain belong to the next input batch.
        var count = m_pending.Reader.Count;
        for (var i = 0; i < count && m_pending.Reader.TryRead(out var action); i++) { action(); }
    }

    internal async ValueTask WaitForPendingWorkAsync(CancellationToken ct) {
        await m_pending.Reader.WaitToReadAsync(ct).ConfigureAwait(false);
    }
}
