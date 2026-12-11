using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

/// <summary>One background GPU job (<see cref="SdfGpuWork"/>) as its timestamps measured it.</summary>
/// <param name="Kind">The category of work the job counts under (<see cref="ISdfGpuWorkClient.Category"/>).</param>
/// <param name="StartMilliseconds">When the job began, in milliseconds on the recording queue's timestamp clock, the one
/// the render graph's frames are timed on (<see cref="GpuFrameTiming"/>).</param>
/// <param name="EndMilliseconds">When the job ended, on the same clock.</param>
public readonly record struct SdfGpuJobSpan(GpuQueueCategory Kind, double StartMilliseconds, double EndMilliseconds);

/// <summary>One residency's frame upload (<see cref="SdfWorldTables.SubmitUpload"/>) as its timestamps measured it: its
/// span on the queue's clock and the parts its marks split it into, which sum to the span.</summary>
/// <param name="Residency">The residency's name (<see cref="SdfWorldTables.DebugLabel"/>).</param>
/// <param name="StartMilliseconds">When the upload began, in milliseconds on the recording queue's timestamp clock, the
/// one the render graph's frames are timed on (<see cref="GpuFrameTiming"/>).</param>
/// <param name="EndMilliseconds">When it ended, on the same clock.</param>
/// <param name="CopiesMilliseconds">The time to its copies' end: the mesh region's owed copies, the probe scenes', the
/// previous tables' and the regions' copies.</param>
/// <param name="StillMilliseconds">The time the still kernel added after the copies.</param>
/// <param name="PoseMilliseconds">The time the pose kernel added after the still kernel.</param>
/// <param name="ShadowsMilliseconds">The time the world's shadow layers added after the posing, to the upload's end.</param>
public readonly record struct SdfUploadSpan(string Residency, double StartMilliseconds, double EndMilliseconds, double CopiesMilliseconds, double StillMilliseconds, double PoseMilliseconds, double ShadowsMilliseconds) {
    /// <summary>Gets the upload's GPU time, in milliseconds: its span on the queue's clock.</summary>
    public double Milliseconds => (EndMilliseconds - StartMilliseconds);
}

/// <summary>
/// The most recent submissions of every residency outside the render graph, each with its span on the queue's clock: the
/// background jobs of every residency's work and every residency's frame upload, for a readout that places them beside a
/// frame's own span, so every millisecond the queue spent between and around the graph's passes is named. A job or an
/// upload is logged as its timestamps are read back, which costs no timestamp of its own; one on a queue without
/// timestamps logs nothing. Presentation only: nothing here reaches simulation state.
/// </summary>
public static class SdfGpuJobLog {
    // Room for a readout window's worth (ShaderPipelineRenderNode.TimingWindow frames) of a few residencies' uploads and
    // every slot of their background work.
    private const int Capacity = 1024;

    private static readonly Lock Gate = new();
    private static readonly SdfGpuJobSpan[] Ring = new SdfGpuJobSpan[Capacity];
    private static long Written;
    private static readonly SdfUploadSpan[] UploadRing = new SdfUploadSpan[Capacity];
    private static long UploadsWritten;

    /// <summary>Returns the logged jobs whose spans touch a span of the queue's clock, oldest first.</summary>
    /// <param name="fromMilliseconds">The span's start, in milliseconds on the queue's timestamp clock.</param>
    /// <param name="toMilliseconds">The span's end.</param>
    /// <returns>The jobs.</returns>
    public static SdfGpuJobSpan[] Between(double fromMilliseconds, double toMilliseconds) {
        lock (Gate) { return Touching(ring: Ring, written: Written, from: fromMilliseconds, to: toMilliseconds, start: static span => span.StartMilliseconds, end: static span => span.EndMilliseconds); }
    }
    /// <summary>Returns the logged uploads whose spans touch a span of the queue's clock, oldest first.</summary>
    /// <param name="fromMilliseconds">The span's start, in milliseconds on the queue's timestamp clock.</param>
    /// <param name="toMilliseconds">The span's end.</param>
    /// <returns>The uploads.</returns>
    public static SdfUploadSpan[] UploadsBetween(double fromMilliseconds, double toMilliseconds) {
        lock (Gate) { return Touching(ring: UploadRing, written: UploadsWritten, from: fromMilliseconds, to: toMilliseconds, start: static span => span.StartMilliseconds, end: static span => span.EndMilliseconds); }
    }

    internal static void Record(GpuQueueCategory kind, double startMilliseconds, double endMilliseconds) {
        lock (Gate) {
            Ring[(int)(Written % Capacity)] = new SdfGpuJobSpan(Kind: kind, StartMilliseconds: startMilliseconds, EndMilliseconds: endMilliseconds);
            Written++;
        }
    }
    internal static void RecordUpload(in SdfUploadSpan upload) {
        lock (Gate) {
            UploadRing[(int)(UploadsWritten % Capacity)] = upload;
            UploadsWritten++;
        }
    }

    // The entries of a ring whose spans touch [from, to], oldest first, under the gate.
    private static T[] Touching<T>(T[] ring, long written, double from, double to, Func<T, double> start, Func<T, double> end) {
        var count = (int)Math.Min(val1: written, val2: Capacity);
        var spans = new List<T>();

        for (var index = 0; (index < count); index++) {
            var span = ring[(int)((written - count + index) % Capacity)];

            if ((end(span) >= from) && (start(span) <= to)) { spans.Add(item: span); }
        }
        return [.. spans.OrderBy(keySelector: start)];
    }
}
