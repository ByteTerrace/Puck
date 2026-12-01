using Puck.SignedDistance;

namespace Puck.SdfVm;

internal sealed partial class SdfMeshBakeGpuWork {
    // At most one partially answered lattice started at each priority. An ordinary lattice can resume as owed
    // if the view starts to need it. Its whole readback was reserved by the original take.
    private Sampling? m_owedSampling;
    private Sampling? m_backgroundSampling;

    private sealed record BakeWindow(Sampling Owner, SdfMeshBakeBatch Batch);

    private static SdfMeshBakeBatch DispatchOf(object job) =>
        job is BakeWindow window ? window.Batch : (SdfMeshBakeBatch)job;

    private BakeWindow? TryResume(SdfProgram field, long work, bool queued, bool owed, ref long held) =>
        TryResume(ref m_owedSampling, field, work, queued, owed, ref held) ??
        TryResume(ref m_backgroundSampling, field, work, queued, owed, ref held);

    // A program that shares the lattice's field (SdfProgram.SharesField: an edit to appearance or shading alone) samples
    // what the windows already answered sampled, so the lattice resumes under it; only another field cancels it.
    private BakeWindow? TryResume(ref Sampling? pending, SdfProgram field, long work, bool queued, bool owed, ref long held) {
        if (pending is null || pending.Busy) { return null; }
        if (pending.Finished || !field.SharesField(other: pending.Field) || !m_bake.CanResume(pending.LogicalBatch, field, out var owesFrame)) {
            pending.Cancel(m_bake, sampled: pending.HasSamples);
            pending = null;
            return null;
        }
        if (owed && !owesFrame) { return null; }
        if (queued && work < pending.LogicalBatch.SplitSampleWork) {
            // The window the hold drains the queue for is the least the rate sizes, which its price must name.
            held = Math.Max(val1: pending.LogicalBatch.SplitSampleWork, val2: m_rate.LeastUnits(most: long.MaxValue));
            return null;
        }
        return pending.Take(work);
    }

    // The logical ticket owns the request and its storage until all ranges answer or the ticket is returned.
    // While Busy, the slot owns the current range; its reader publishes the answer before returning the slot.
    private sealed class Sampling(SdfProgram field, SdfMeshBakeBatch logicalBatch) {
        private readonly SdfMeshBakeRequest m_request = logicalBatch.Lattices[0];
        private SdfMeshPathBake.AnsweredSamples? m_samples;
        private int m_answered;

        public volatile bool Busy;
        public SdfProgram Field { get; } = field;
        public SdfMeshBakeBatch LogicalBatch { get; } = logicalBatch;
        public bool HasSamples => m_answered != 0;
        public bool Finished { get; private set; }

        public BakeWindow Take(long work) {
            var count = (int)Math.Clamp(work / LogicalBatch.SplitSampleWork, 1L, m_request.Samples - m_answered);
            var window = m_request.SampleWindow(m_answered, count);
            var dispatch = new SdfMeshBakeBatch([window], LogicalBatch.Tickets) {
                Poses = LogicalBatch.Poses,
                Sampled = LogicalBatch.Sampled,
                SampledHandles = LogicalBatch.SampledHandles,
                GpuWork = count * LogicalBatch.SplitSampleWork,
            };

            Busy = true;
            return new BakeWindow(this, dispatch);
        }

        public void Answer(SdfMeshPathBake bake, in SdfMeshBakeRequest window, SdfGpuWorkReadback readback) {
            if (m_samples is null) {
                m_samples = new SdfMeshPathBake.AnsweredSamples(bake, LogicalBatch.TakeReadback());
                m_samples.Storage.Resize(clear: false, length: m_request.OutputBytes, preserve: false);
            }
            var destination = m_samples.Storage.GetSpan();
            var count = window.Samples;
            var primaryBytes = count * sizeof(uint);
            readback.ReadRange(destination.Slice(m_answered * sizeof(uint), primaryBytes), 0);

            var extraStride = (m_request.OutputWordsPerSample - 1) * sizeof(uint);
            if (extraStride != 0) {
                var offset = m_request.Samples * sizeof(uint) + m_answered * extraStride;
                readback.ReadRange(destination.Slice(offset, count * extraStride), primaryBytes);
            }
            m_answered += count;
            if (m_answered < m_request.Samples) { return; }

            bake.Complete(LogicalBatch, m_samples);
            m_samples.Release();
            m_samples = null;
            Finished = true;
        }

        public void Cancel(SdfMeshPathBake bake, bool sampled) {
            if (Finished) { return; }
            m_samples?.Release();
            m_samples = null;
            bake.Abandon(LogicalBatch, sampled);
            Finished = true;
        }
    }
}
