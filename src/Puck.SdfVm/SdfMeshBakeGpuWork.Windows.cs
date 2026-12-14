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

    private BakeWindow? TryResume(SdfProgram field, long work, bool queued, bool owed, double span, ref double held) =>
        TryResume(ref m_owedSampling, field, work, queued, owed, span, ref held) ??
        TryResume(ref m_backgroundSampling, field, work, queued, owed, span, ref held);

    // A program that shares the lattice's field (SdfProgram.SharesField: an edit to appearance or shading alone) samples
    // what the windows already answered sampled, so the lattice resumes under it; only another field cancels it, once
    // the windows in flight have answered. Each take hands out the lattice's next window while any is left, whatever
    // windows of it are still in flight: the windows are disjoint ranges of one lattice, so each frame's allowance queues
    // its own windows rather than one window a round trip through the queue.
    private BakeWindow? TryResume(ref Sampling? pending, SdfProgram field, long work, bool queued, bool owed, double span, ref double held) {
        if (pending is null) { return null; }
        if (pending.Finished) {
            pending = null;
            return null;
        }
        var owesFrame = false;
        var deferred = false;

        if (!field.SharesField(other: pending.Field) || !m_bake.CanResume(pending.LogicalBatch, field, out owesFrame, out deferred)) {
            // A gate a worker holds leaves the lattice as it stands, for the take its release offers.
            if (deferred) { return null; }
            pending.Cancel(m_bake);
            if (pending.Finished) { pending = null; }
            return null;
        }
        if (!pending.Untaken || (owed && !owesFrame)) { return null; }
        // A full-field window can cost much more per instruction than a masked
        // lattice interleaved with it. Keep its own last timing across the split.
        if (pending.SecondsPerUnit > 0 && double.IsFinite(span)) {
            var local = span / pending.SecondsPerUnit;
            if (local < work) { work = Math.Max(1L, (long)local); }
        }
        if (queued && (work < pending.LeastWork)) {
            // The window the hold drains the queue for is the least the rate sizes to the take's span, which its price must
            // name.
            held = Math.Max(pending.LeastWork * pending.SecondsPerUnit,
                m_rate.SecondsOf(Math.Max(pending.LeastWork, m_rate.LeastUnits(most: long.MaxValue, span: span))));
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
        private readonly List<(int First, int Count)> m_returned = [];

        // The price the lattice was taken at, which counts its windows' work and the walks their measurements fit.
        public SdfMeshPathBake.BakePrice Price { get; } = price;
        private SdfMeshPathBake.AnsweredSamples? m_samples;
        private int m_next;
        private int m_answered;
        private int m_inFlight;
        private bool m_cancelled;
        private bool m_failed;
        private volatile bool m_finished;

        public double SecondsPerUnit { get; set; }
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
        // The work of the least window the next take may hand out: BakePrice.LeastRows of the range it takes from, or all of
        // them (Fit).
        public long LeastWork {
            get {
                lock (m_gate) {
                    var left = ((m_returned.Count > 0) ? m_returned[^1].Count : (m_request.Samples - m_next));

                    return (Math.Min(val1: Math.Max(val1: left, val2: 1), val2: SdfMeshPathBake.BakePrice.LeastRows) * LogicalBatch.SplitSampleWork);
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
        // The samples from `first`, at least BakePrice.LeastRows or all `left`, and at most `left`, whose work fits `work`,
        // and their work: a surface lattice's rows each at its own kind's work, every other lattice's at the lattice's
        // average. Fewer rows than BakePrice.LeastRows would take about as long on the queue, the device walking them no
        // faster than its heaviest alone.
        private (int Count, long Work) Fit(int first, int left, long work) {
            var least = Math.Min(val1: left, val2: SdfMeshPathBake.BakePrice.LeastRows);

            if (!m_request.Searches) {
                var row = LogicalBatch.SplitSampleWork;
                var most = (int)Math.Clamp((work / row), least, left);

                return (most, (most * row));
            }

            var edges = m_request.Edges.Span.Slice(start: first, length: left);
            var count = 0;
            var taken = 0L;

            for (; count < edges.Length; count++) {
                var row = ((edges[count] == System.Numerics.Vector4.Zero) ? m_rowWork.Plain : m_rowWork.Searched);

                if ((count >= least) && ((taken + row) > work)) { break; }
                taken += row;
            }
            return (count, taken);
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
        // Invariant: the lattice resolves once, to its bake's Complete or its Abandon, and only the resolver touches its
        // samples after. The one door is the claim under m_gate (Claim): it sets m_finished and takes m_samples out of
        // the lattice in the same hold, so a Cancel or Dispose on the taking thread that races the last answer's
        // completion on a reader finds the lattice finished and leaves it, rather than abandoning it and releasing the
        // samples Complete is decoding.
        private void Settle(SdfMeshPathBake bake, int answered, (int First, int Count) returned) {
            bool complete;
            bool abandon;
            SdfMeshPathBake.AnsweredSamples? samples = null;
            var sampled = false;

            lock (m_gate) {
                m_inFlight--;
                m_answered += answered;
                if (returned.Count > 0) { m_returned.Add(item: returned); }
                complete = (!m_cancelled && (m_answered == m_request.Samples) && Claim(samples: out samples, sampled: out _));
                abandon = (m_cancelled && (m_inFlight == 0) && Claim(samples: out samples, sampled: out sampled));
            }
            if (complete) {
                try {
                    bake.Complete(LogicalBatch, samples!);
                } catch {
                    samples!.Release();
                    bake.Abandon(LogicalBatch, sampled: true);
                    throw;
                }
                samples!.Release();
            } else if (abandon) {
                Resolve(bake: bake, samples: samples, sampled: sampled);
            }
        }

        private void Abandon(SdfMeshPathBake bake) {
            SdfMeshPathBake.AnsweredSamples? samples;
            bool sampled;

            lock (m_gate) {
                if (!Claim(samples: out samples, sampled: out sampled)) { return; }
            }
            Resolve(bake: bake, samples: samples, sampled: sampled);
        }
        // Hands a claimed lattice back to its group, releasing what it had answered.
        private void Resolve(SdfMeshPathBake bake, SdfMeshPathBake.AnsweredSamples? samples, bool sampled) {
            samples?.Release();
            bake.Abandon(LogicalBatch, sampled);
        }
        // The one claim of the lattice's resolution, under m_gate: false when another already claimed it, otherwise the
        // lattice is finished and its samples are the claimer's.
        private bool Claim(out SdfMeshPathBake.AnsweredSamples? samples, out bool sampled) {
            samples = null;
            sampled = false;
            if (m_finished) { return false; }
            m_finished = true;
            sampled = (m_failed || (m_answered != 0));
            samples = m_samples;
            m_samples = null;
            return true;
        }
    }
}
