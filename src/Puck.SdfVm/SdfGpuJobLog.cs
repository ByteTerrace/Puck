using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

/// <summary>One background GPU job (<see cref="SdfGpuWork"/>) as its timestamps measured it.</summary>
/// <param name="Kind">The category of work the job counts under (<see cref="ISdfGpuWorkClient.Category"/>).</param>
/// <param name="StartMilliseconds">When the job began, in milliseconds on the recording queue's timestamp clock, the one
/// the render graph's frames are timed on (<see cref="GpuFrameTiming"/>).</param>
/// <param name="EndMilliseconds">When the job ended, on the same clock.</param>
public readonly record struct SdfGpuJobSpan(GpuQueueCategory Kind, double StartMilliseconds, double EndMilliseconds);

/// <summary>
/// The most recent background GPU jobs of every residency's work, each with its span on the queue's clock, for a readout
/// that places them beside a frame's own span: a frame that ran long or began late can be read against the probe relights,
/// bakes and uploads that held the queue around it. A job is logged as its timestamps are read back, which costs no
/// timestamp of its own; a service on a queue without timestamps logs nothing. Presentation only: nothing here reaches
/// simulation state.
/// </summary>
public static class SdfGpuJobLog {
    private const int Capacity = 256;

    private static readonly Lock Gate = new();
    private static readonly SdfGpuJobSpan[] Ring = new SdfGpuJobSpan[Capacity];
    private static long Written;

    /// <summary>Returns the logged jobs whose spans touch a span of the queue's clock, oldest first.</summary>
    /// <param name="fromMilliseconds">The span's start, in milliseconds on the queue's timestamp clock.</param>
    /// <param name="toMilliseconds">The span's end.</param>
    /// <returns>The jobs.</returns>
    public static SdfGpuJobSpan[] Between(double fromMilliseconds, double toMilliseconds) {
        lock (Gate) {
            var count = (int)Math.Min(val1: Written, val2: Capacity);
            var spans = new List<SdfGpuJobSpan>();

            for (var index = 0; (index < count); index++) {
                var span = Ring[(int)((Written - count + index) % Capacity)];

                if ((span.EndMilliseconds >= fromMilliseconds) && (span.StartMilliseconds <= toMilliseconds)) { spans.Add(item: span); }
            }
            return [.. spans.OrderBy(keySelector: static span => span.StartMilliseconds)];
        }
    }

    internal static void Record(GpuQueueCategory kind, double startMilliseconds, double endMilliseconds) {
        lock (Gate) {
            Ring[(int)(Written % Capacity)] = new SdfGpuJobSpan(Kind: kind, StartMilliseconds: startMilliseconds, EndMilliseconds: endMilliseconds);
            Written++;
        }
    }
}
