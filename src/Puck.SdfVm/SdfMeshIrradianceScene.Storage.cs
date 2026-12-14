using Puck.Abstractions.Memory;
using Puck.Abstractions.Waiting;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradianceScene {
    /// <summary>Releases CPU traversal tables once the last reader leaves. Mesh identities, braid bounds and
    /// device addresses survive. CPU queries and later device uploads materialize only the tables they read.</summary>
    public void ReleaseHierarchy() {
        m_content.Trim();
        foreach (var geometry in m_geometries.Values) { geometry.Trim(); }
        foreach (var entry in m_retained) { entry.Value.Trim(); }
    }

    // Shared across scene versions and device residencies. A CPU traversal or upload chunk holds a reader
    // across every borrowed span. The writer can take an idle table (zero readers) only. It never holds a
    // scene, library or upload gate while rebuilding. A frame cannot queue behind a mesh restore.
    internal abstract class TraceRows {
        private const int Absent = -1;
        private readonly Lock m_gate = new();
        private int m_readers;
        private volatile bool m_trim;
        private bool m_closed;
        protected bool Present => Volatile.Read(ref m_readers) != Absent;

        protected abstract void Free();
        protected abstract bool Rebuild();

        public readonly ref struct Reader(TraceRows? rows) {
            public bool Available => rows is not null;
            public void Dispose() => rows?.Leave();
        }

        public Reader Read() {
            var held = ReadResident();
            return held.Available ? held : Restore();
        }

        public Reader ReadResident() {
            while (true) {
                var observed = Volatile.Read(ref m_readers);
                if (observed == Absent) { return default; }
                if (Interlocked.CompareExchange(ref m_readers, observed + 1, observed) == observed) { return new(this); }
            }
        }

        private Reader Restore() {
            if (HostWaits.PumpAllowance is not null) {
                if (!m_gate.TryEnter()) { return default; }
            } else {
                m_gate.Enter();
            }
            try {
                if (m_closed) { return default; }
                if (!Present) {
                    try {
                        if (!Rebuild()) { return default; }
                    } catch (Exception error) when (HostMemoryRefusedException.Of(error) is not null) {
                        // A partial hierarchy is never a readable table. Leave the upload
                        // owed so the next reader can retry once the pool has room.
                        Free();
                        return default;
                    } catch {
                        Free();
                        throw;
                    }
                    m_trim = false;
                    Volatile.Write(ref m_readers, 1);
                    // CPU fallback and replacement-device uploads can span thousands of rays or chunks.
                    // Share the reconstruction for a window without pinning a retired scene.
                    lock (Pending) {
                        Pending.Enqueue((new(this), System.Diagnostics.Stopwatch.GetTimestamp()));
                    }
                    return new(this);
                }
                return Read();
            } finally { m_gate.Exit(); }
        }
        private void Leave() {
            if (Interlocked.Decrement(ref m_readers) == 0 && m_trim) { Trim(); }
        }
        public void Trim() {
            lock (m_gate) {
                m_trim = true;
                if (Interlocked.CompareExchange(ref m_readers, Absent, 0) == 0) { Free(); }
            }
        }
        protected void Close() {
            lock (m_gate) {
                m_closed = true;
                Trim();
            }
        }

        private static readonly Queue<(WeakReference<TraceRows> Rows, long Stamp)> Pending = [];

        internal static void ReleaseIdle(long cutoff) {
            while (true) {
                WeakReference<TraceRows> next;
                lock (Pending) {
                    if (!Pending.TryPeek(out var first) || first.Stamp > cutoff) { return; }
                    next = Pending.Dequeue().Rows;
                }
                // Idle polling runs on the frame. A writer already rebuilding will queue a
                // new deadline when it finishes, so an old one never waits for it.
                if (next.TryGetTarget(out var rows) && rows.m_gate.TryEnter()) {
                    try { rows.Trim(); } finally { rows.m_gate.Exit(); }
                }
            }
        }
    }
}
