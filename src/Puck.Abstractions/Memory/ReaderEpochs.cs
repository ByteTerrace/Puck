namespace Puck.Abstractions.Memory;

/// <summary>
/// Defers the reuse of storage that readers outside an owner's lock may still be reading: epoch-based reclamation. A
/// reader takes a <see cref="Hold"/> for the span in which it reads published storage; an owner that unlinks a piece of
/// storage (no table it publishes names it any more) retires it here, and <see cref="Reclaim"/> hands it back only once
/// every hold that entered in its retirement's epoch or earlier has closed; a hold that enters in a later epoch reads
/// only what the owner publishes after the retirement and never delays it. The storage then goes back to its pool, so a
/// reader never sees it rewritten by another use while it reads.
/// <para>
/// Two counters, by the parity of the epoch a hold entered in, carry every hold; the epoch advances only when the
/// counter of the epoch before the current one is empty, and an advance frees what was retired two epochs back. A hold
/// is lock-free (one increment and one re-read of the epoch to enter, one decrement to leave) and never waits; retiring
/// and reclaiming take the instance's own lock, so any thread may call them. A reader that keeps a published reference
/// past its hold, or reads without one, is outside this guarantee.
/// </para>
/// <para>
/// The retired storage is kept on lists threaded through the items themselves (<see cref="EpochRetired{T}"/>), so
/// <see cref="Retire"/> allocates nothing and cannot fail: an owner may retire under its own lock, in the middle of a
/// write it must finish, without that write resting on the managed heap.
/// </para>
/// </summary>
/// <typeparam name="T">The retired storage.</typeparam>
public sealed class ReaderEpochs<T> where T : EpochRetired<T> {
    private readonly Lock m_gate = new();
    // Holds admitted in an even and an odd epoch.
    private readonly long[] m_active = new long[2];
    // What was retired in the last even and odd epoch, oldest first, each a list threaded through its items, and how many
    // each holds: freed once both of the epochs that could reach it have no hold.
    private readonly T?[] m_first = new T?[2];
    private readonly T?[] m_last = new T?[2];
    private readonly int[] m_count = new int[2];
    private long m_epoch;

    /// <summary>Gets the number of retired items not yet reclaimed.</summary>
    public int Pending {
        get {
            lock (m_gate) { return (m_count[0] + m_count[1]); }
        }
    }

    /// <summary>Gets a lock-free hint that <see cref="Reclaim"/> could hand back storage. A worker can check this
    /// after its last write without polling a busy reader. A concurrent hold or retirement can change the answer.
    /// Only <see cref="Reclaim"/> decides what is safe to release.</summary>
    public bool CanReclaim {
        get {
            var current = (int)(Volatile.Read(location: ref m_epoch) & 1L);
            var previous = current ^ 1;

            // The first advance frees the previous bucket. The second also needs the current readers to have left.
            return Volatile.Read(location: ref m_active[previous]) == 0L &&
                (Volatile.Read(location: ref m_count[previous]) != 0 ||
                 (Volatile.Read(location: ref m_count[current]) != 0 && Volatile.Read(location: ref m_active[current]) == 0L));
        }
    }

    /// <summary>Opens a hold for a span of reads of published storage; disposing it ends the hold.</summary>
    /// <returns>The hold.</returns>
    public Hold Enter() {
        while (true) {
            var epoch = Volatile.Read(location: ref m_epoch);
            var parity = (int)(epoch & 1L);

            _ = Interlocked.Increment(location: ref m_active[parity]);
            // An advance between the read and the increment counted no hold here; enter again under the new epoch.
            if (Volatile.Read(location: ref m_epoch) == epoch) { return new Hold(owner: this, parity: parity); }
            _ = Interlocked.Decrement(location: ref m_active[parity]);
        }
    }
    /// <summary>Retires storage that no table the owner publishes names any more. Allocates nothing.</summary>
    /// <param name="item">The storage, which the owner neither publishes nor retires again until it is reclaimed.</param>
    public void Retire(T item) {
        ArgumentNullException.ThrowIfNull(argument: item);
        lock (m_gate) {
            var parity = (int)(m_epoch & 1L);

            item.NextRetired = null;
            if (m_last[parity] is { } last) { last.NextRetired = item; } else { m_first[parity] = item; }
            m_last[parity] = item;
            m_count[parity]++;
        }
    }
    /// <summary>Hands each retired item no open hold can reach to <paramref name="release"/>, oldest first, advancing the
    /// epoch as far as the holds allow (at most twice, which frees everything when no hold is open).</summary>
    /// <param name="release">Receives each reclaimable item once, under the instance's lock; it must not enter, retire
    /// or reclaim on this instance.</param>
    /// <returns>The number of items released.</returns>
    public int Reclaim(Action<T> release) {
        ArgumentNullException.ThrowIfNull(argument: release);
        var released = 0;

        lock (m_gate) {
            for (var step = 0; (step < 2); step++) {
                var next = (int)((m_epoch + 1L) & 1L);

                // The holds that share the next epoch's counter entered two epochs back; while one is open, what was
                // retired then may still be read.
                if (Interlocked.Read(location: ref m_active[next]) != 0L) { break; }
                var item = m_first[next];

                released += m_count[next];
                (m_first[next], m_last[next], m_count[next]) = (null, null, 0);
                while (item is not null) {
                    var following = item.NextRetired;

                    item.NextRetired = null;
                    release(obj: item);
                    item = following;
                }
                Volatile.Write(location: ref m_epoch, value: (m_epoch + 1L));
            }
        }
        return released;
    }

    /// <summary>One reader's hold; disposing it ends the hold once.</summary>
    public struct Hold : IDisposable {
        private ReaderEpochs<T>? m_owner;
        private readonly int m_parity;

        internal Hold(ReaderEpochs<T> owner, int parity) { m_owner = owner; m_parity = parity; }

        /// <summary>Gets whether the hold is open.</summary>
        public readonly bool IsOpen => (m_owner is not null);

        /// <summary>Ends the hold.</summary>
        public void Dispose() {
            if (m_owner is not { } owner) { return; }
            m_owner = null;
            _ = Interlocked.Decrement(location: ref owner.m_active[m_parity]);
        }
    }
}
/// <summary>Storage a <see cref="ReaderEpochs{T}"/> retires. It carries the link of the list its epoch keeps it on, so
/// retiring it allocates nothing.</summary>
/// <typeparam name="T">The storage's own type.</typeparam>
public abstract class EpochRetired<T> where T : EpochRetired<T> {
    // The item retired after this one in the same epoch; the epochs' alone, under their lock.
    internal T? NextRetired;
}
