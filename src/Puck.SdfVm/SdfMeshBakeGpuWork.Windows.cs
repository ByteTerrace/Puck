using Puck.SignedDistance;

namespace Puck.SdfVm;

internal sealed partial class SdfMeshBakeGpuWork {
    // At most one partially answered lattice started at each priority. An ordinary lattice can resume as owed
    // if the view starts to need it. Its whole readback was reserved by the original take.
    private Sampling? m_owedSampling;
    private Sampling? m_backgroundSampling;

    // One window of a split lattice: the samples [First, First + Batch's samples) of its owner's lattice.
    private sealed record BakeWindow(Sampling Owner, SdfMeshBakeBatch Batch, int First);

    private static SdfMeshBakeBatch DispatchOf(object job) =>
        job is BakeWindow window ? window.Batch : (SdfMeshBakeBatch)job;

    private BakeWindow? TryResume(SdfProgram field, long work, bool queued, bool owed, double span, ref long held) =>
        TryResume(ref m_owedSampling, field, work, queued, owed, span, ref held) ??
        TryResume(ref m_backgroundSampling, field, work, queued, owed, span, ref held);

    // A program that shares the lattice's field (SdfProgram.SharesField: an edit to appearance or shading alone) samples
    // what the windows already answered sampled, so the lattice resumes under it; only another field cancels it, once
    // the windows in flight have answered. Each take hands out the lattice's next window while any is left, whatever
    // windows of it are still in flight: the windows are disjoint ranges of one lattice, so each frame's allowance queues
    // its own windows rather than one window a round trip through the queue.
    private BakeWindow? TryResume(ref Sampling? pending, SdfProgram field, long work, bool queued, bool owed, double span, ref long held) {
        if (pending is null) { return null; }
        if (pending.Finished) {
            pending = null;
            return null;
        }
        if (!field.SharesField(other: pending.Field) || !m_bake.CanResume(pending.LogicalBatch, field, out var owesFrame)) {
            pending.Cancel(m_bake);
            if (pending.Finished) { pending = null; }
            return null;
        }
        if (!pending.Untaken || (owed && !owesFrame)) { return null; }
        if (queued && (work < pending.LeastWork)) {
            // The window the hold drains the queue for is the least the rate sizes to the take's span, which its price must
            // name.
            held = Math.Max(val1: pending.LeastWork, val2: m_rate.LeastUnits(most: long.MaxValue, span: span));
            return null;
        }
        return pending.Take(work);
    }

    // The logical ticket owns the request and its storage until all ranges answer or the ticket is returned.
    // Invariant: every sample of the lattice is in exactly one of untaken (from m_next on, or a returned range), in flight
    // (a window a slot holds) or answered, and the storage is written only at in-flight windows' ranges, which are
    // disjoint. The one gate (m_gate) moves a range between those states; the lattice completes when the answered count
    // reaches its samples, and is abandoned only once no window is in flight, so no reader writes freed storage.
    private sealed class Sampling(SdfProgram field, SdfMeshBakeBatch logicalBatch, SdfMeshPathBake.BakePrice price) {
        private readonly Lock m_gate = new();
        private readonly SdfMeshBakeRequest m_request = logicalBatch.Lattices[0];
        // A surface lattice's plain and searched rows' work under the price the lattice was taken at: its windows are
        // sized by the rows they hold, the searched rows standing after the plain ones.
        private readonly (long Plain, long Searched) m_rowWork = price.RowWork(in logicalBatch.Lattices[0], logicalBatch.SplitSampleWork);
        // The price the lattice was taken at, whose knee each window holds at least (BakePrice.LeastRows) and prices
        // beside its rows (BakePrice.Units).
        private readonly SdfMeshPathBake.BakePrice m_price = price;
        private readonly List<(int First, int Count)> m_returned = [];
        private SdfMeshPathBake.AnsweredSamples? m_samples;
        private int m_next;
        private int m_answered;
        private int m_inFlight;
        private bool m_cancelled;
        private bool m_failed;
        private volatile bool m_finished;

        public SdfProgram Field { get; } = field;
        public SdfMeshBakeBatch LogicalBatch { get; } = logicalBatch;
        // Whether the lattice is answered or handed back: nothing of it is left to take, fly or answer.
        public bool Finished => m_finished;
        // Whether a window of it is left to take.
        public bool Untaken {
            get {
                lock (m_gate) { return (!m_cancelled && ((m_next < m_request.Samples) || (m_returned.Count > 0))); }
            }
        }
        // The units of the least window the next take may hand out: the knee's rows of the range it takes from, or all of
        // them, beside its heaviest row (Fit).
        public long LeastWork {
            get {
                lock (m_gate) {
                    var left = ((m_returned.Count > 0) ? m_returned[^1].Count : (m_request.Samples - m_next));

                    return m_price.Units(work: (Math.Min(val1: Math.Max(val1: left, val2: 1), val2: m_price.LeastRows) * LogicalBatch.SplitSampleWork), critical: m_rowWork.Searched);
                }
            }
        }

        public BakeWindow Take(long work) {
            int first;
            int count;
            long taken;

            lock (m_gate) {
                int left;

                if (m_returned.Count > 0) {
                    (first, left) = m_returned[^1];
                } else {
                    first = m_next;
                    left = (m_request.Samples - m_next);
                }
                (count, taken) = Fit(first: first, left: left, work: work);
                if (m_returned.Count > 0) {
                    if (count == left) { m_returned.RemoveAt(index: m_returned.Count - 1); } else { m_returned[^1] = ((first + count), (left - count)); }
                } else {
                    m_next += count;
                }
                m_inFlight++;
            }

            var window = m_request.SampleWindow(first, count);
            var dispatch = new SdfMeshBakeBatch([window], LogicalBatch.Tickets) {
                Poses = LogicalBatch.Poses,
                Sampled = LogicalBatch.Sampled,
                SampledHandles = LogicalBatch.SampledHandles,
                GpuWork = taken,
            };

            return new BakeWindow(this, dispatch, first);
        }
        // The samples from `first`, at least the knee's rows (BakePrice.LeastRows) or all `left`, and at most `left`, whose
        // units fit `work`, and their units: a surface lattice's rows each at its own kind's work, every other lattice's at
        // the lattice's average, and beside them the knee's rows of the heaviest row taken (BakePrice.Units). Fewer rows than
        // the knee would take as long on the queue, the device walking them no faster than its heaviest alone.
        private (int Count, long Work) Fit(int first, int left, long work) {
            var least = Math.Min(val1: left, val2: m_price.LeastRows);

            if (!m_request.Searches) {
                var row = LogicalBatch.SplitSampleWork;
                var reserve = m_price.Units(work: 0L, critical: row);
                var most = (int)Math.Clamp(((work - reserve) / row), least, left);

                return (most, m_price.Units(work: (most * row), critical: row));
            }

            var edges = m_request.Edges.Span.Slice(start: first, length: left);
            var count = 0;
            var taken = 0L;
            var critical = 0L;

            for (; count < edges.Length; count++) {
                var row = ((edges[count] == System.Numerics.Vector4.Zero) ? m_rowWork.Plain : m_rowWork.Searched);
                var heaviest = Math.Max(val1: critical, val2: row);

                if ((count >= least) && (m_price.Units(work: (taken + row), critical: heaviest) > work)) { break; }
                taken += row;
                critical = heaviest;
            }
            return (count, m_price.Units(work: taken, critical: critical));
        }

        // Copies one window's samples into the lattice's storage at the window's own range, from a reader of its own:
        // readers of several windows run at once, each writing a range no other window holds. The window is settled
        // whether or not its answer throws.
        public void Answer(SdfMeshPathBake bake, BakeWindow window, SdfGpuWorkReadback readback) {
            var count = window.Batch.Lattices[0].Samples;
            var primaryBytes = count * sizeof(uint);

            try {
                Span<byte> destination;

                lock (m_gate) {
                    if (m_samples is null) {
                        m_samples = new SdfMeshPathBake.AnsweredSamples(bake, LogicalBatch.TakeReadback());
                        m_samples.Storage.Resize(clear: false, length: m_request.OutputBytes, preserve: false);
                    }
                    destination = m_samples.Storage.GetSpan();
                }
                readback.ReadRange(destination.Slice(window.First * sizeof(uint), primaryBytes), 0);

                var extraStride = (m_request.OutputWordsPerSample - 1) * sizeof(uint);

                if (extraStride != 0) {
                    var offset = m_request.Samples * sizeof(uint) + window.First * extraStride;
                    readback.ReadRange(destination.Slice(offset, count * extraStride), primaryBytes);
                    if (m_request.Searches) { TallySearches(answers: System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(destination.Slice(offset, count * extraStride)), bake: bake, rows: count); }
                }
            } catch {
                Fail(bake: bake);
                throw;
            }
            Settle(bake: bake, answered: count, returned: default);
        }

        // A window handed back before it reached the queue: its range is taken again.
        public void Return(SdfMeshPathBake bake, BakeWindow window) => Settle(bake: bake, answered: 0, returned: (window.First, window.Batch.Lattices[0].Samples));

        // Settles a window whose answer failed: the lattice goes back to its group once no other window is in flight.
        public void Fail(SdfMeshPathBake bake) {
            lock (m_gate) {
                m_cancelled = true;
                m_failed = true;
            }
            Settle(bake: bake, answered: 0, returned: default);
        }

        // Hands the lattice back to its group: at once with no window in flight, otherwise when the last answers.
        public void Cancel(SdfMeshPathBake bake) {
            lock (m_gate) {
                if (m_finished || m_cancelled) { return; }
                m_cancelled = true;
                if (m_inFlight > 0) { return; }
            }
            Abandon(bake: bake);
        }

        // Called on the recording thread when its service disposes the client, with no window in flight.
        public void Dispose(SdfMeshPathBake bake) {
            lock (m_gate) { m_cancelled = true; }
            Abandon(bake: bake);
        }

        // Moves one in-flight window to answered or untaken, then completes or abandons the lattice when that was the
        // last it waited for.
        private void Settle(SdfMeshPathBake bake, int answered, (int First, int Count) returned) {
            bool complete;
            bool abandon;

            lock (m_gate) {
                m_inFlight--;
                m_answered += answered;
                if (returned.Count > 0) { m_returned.Add(item: returned); }
                complete = (!m_cancelled && (m_answered == m_request.Samples));
                abandon = (m_cancelled && (m_inFlight == 0));
            }
            if (complete) {
                try {
                    bake.Complete(LogicalBatch, m_samples!);
                } catch {
                    lock (m_gate) {
                        m_cancelled = true;
                        m_failed = true;
                    }
                    Abandon(bake: bake);
                    throw;
                }
                m_samples!.Release();
                m_samples = null;
                m_finished = true;
            } else if (abandon) {
                Abandon(bake: bake);
            }
        }

        private void Abandon(SdfMeshPathBake bake) {
            bool sampled;

            lock (m_gate) {
                if (m_finished) { return; }
                m_finished = true;
                sampled = (m_failed || (m_answered != 0));
            }
            m_samples?.Release();
            m_samples = null;
            bake.Abandon(LogicalBatch, sampled);
        }
    }
}
