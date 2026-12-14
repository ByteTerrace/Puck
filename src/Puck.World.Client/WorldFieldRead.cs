using Puck.Abstractions.Memory;
using Puck.SignedDistance.Queries;

namespace Puck.World.Client;

/// <summary>A borrow of one published query field. Keep the borrow until every read, including any
/// forked work, has ended. Dispose it once. A default borrow has no field.</summary>
public struct WorldFieldRead : IDisposable {
    private ReaderEpochs<WorldQueryField>.Hold m_hold;
    private WorldFieldSlot? m_slot;

    internal WorldFieldRead(WorldFieldSlot? slot, ReaderEpochs<WorldQueryField>.Hold hold, WorldQueryField? field) {
        m_slot = slot;
        m_hold = hold;
        Field = field;
    }

    /// <summary>Gets the field visible at entry, or null when none is published.</summary>
    public WorldQueryField? Field { get; private set; }

    /// <inheritdoc/>
    public void Dispose() {
        Field = null;
        m_hold.Dispose();
        m_slot?.Drain();
        m_slot = null;
    }
}

// Each slot owns its publications. A responding-only replacement can share its fixed part with
// several still-readable revisions. Count each publication until its own grace period ends.
internal sealed class WorldFieldSlot {
    private readonly ReaderEpochs<WorldQueryField> m_epochs = new();
    private readonly Lock m_gate = new();
    private readonly Dictionary<SdfFieldEvaluator, int> m_uses = new(ReferenceEqualityComparer.Instance);
    private WorldQueryField? m_current;
    private int m_pending;

    public WorldFieldRead Read() {
        var hold = m_epochs.Enter();
        return new(this, hold, Volatile.Read(ref m_current));
    }

    public void Publish(WorldQueryField? next) {
        lock (m_gate) {
            if (ReferenceEquals(next, m_current)) { return; }
            if (next is not null) {
                next.Attach(this);
                Retain(next.Fixed);
                if (next.Responding is { } responding) { Retain(responding); }
            }
            if (Interlocked.Exchange(ref m_current, next) is { } old) {
                m_epochs.Retire(old);
                Volatile.Write(ref m_pending, 1);
                Drain();
            }
        }
    }

    public void Drain() {
        if (Volatile.Read(ref m_pending) == 0) { return; }
        lock (m_gate) {
            m_epochs.Reclaim(Release);
            Volatile.Write(ref m_pending, m_epochs.Pending);
        }
    }

    private void Retain(SdfFieldEvaluator part) => m_uses[part] = m_uses.GetValueOrDefault(part) + 1;

    private void Release(WorldQueryField field) {
        ReleasePart(field.Fixed);
        if (field.Responding is { } responding) { ReleasePart(responding); }
    }

    private void ReleasePart(SdfFieldEvaluator part) {
        if (m_uses[part] == 1) {
            m_uses.Remove(part);
            part.Dispose();
        } else { m_uses[part]--; }
    }
}
