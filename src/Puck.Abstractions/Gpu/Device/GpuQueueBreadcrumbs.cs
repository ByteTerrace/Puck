using System.Globalization;
using System.Runtime.InteropServices;

namespace Puck.Abstractions.Gpu;

/// <summary>Where in a queue's progress a breadcrumb is written (<see cref="IGpuBreadcrumbWriter"/>).</summary>
public enum GpuBreadcrumbPoint : byte {
    /// <summary>Once every command recorded before it has started: Direct3D 12's <c>MARKER_IN</c>, Vulkan's
    /// <c>TOP_OF_PIPE</c>.</summary>
    Began = 0,
    /// <summary>Once every command recorded before it has completed: Direct3D 12's <c>MARKER_OUT</c>, Vulkan's
    /// <c>BOTTOM_OF_PIPE</c>.</summary>
    Completed = 1,
}

/// <summary>A backend's way to record a breadcrumb into a command buffer (<see cref="GpuQueueBreadcrumbs"/>): two 32-bit
/// words the queue writes into a host-readable buffer when its progress reaches the point.</summary>
public interface IGpuBreadcrumbWriter {
    /// <summary>Records the write of a scope's label number and sequence, as two consecutive 32-bit words, into the
    /// buffer at an offset, performed by the queue when it reaches <paramref name="point"/>.</summary>
    /// <param name="commandBuffer">The command buffer being recorded.</param>
    /// <param name="buffer">The breadcrumb buffer's native handle (<see cref="IGpuBuffer.BufferHandle"/>).</param>
    /// <param name="offsetBytes">The byte of the buffer the first word lands at, a multiple of four.</param>
    /// <param name="point">When the queue performs the write.</param>
    /// <param name="label">The first word: the scope's label number (<see cref="GpuLabelTable"/>).</param>
    /// <param name="sequence">The second word: the scope's sequence, in the order its recording opened it.</param>
    void Write(nint commandBuffer, nint buffer, uint offsetBytes, GpuBreadcrumbPoint point, uint label, uint sequence);
}

/// <summary>
/// Live breadcrumbs of one device queue: the one door through which both backends' recorders mark every command scope
/// they open (<see cref="IGpuRecorder.BeginDebugGroup"/>), the boundary the render graph's passes, their GPU timing,
/// capture-tool labels and Vulkan's loss checkpoints already share. As a scope opens, the queue is asked to write the
/// scope's label number and sequence into a host-readable buffer once everything before it has started; as it closes,
/// once everything up to its close has completed. A stalled fence wait on any thread (<see cref="GpuFenceWait.Witness"/>)
/// reads the buffer and names the last scope the queue began and the last it completed, while the device is still
/// alive, which a removal record cannot do for a device that never stops (WARP, a validated device, a queue waiting on a
/// value nothing signals).
/// <para>Layout, in 32-bit words: the last scope begun, as its label number and sequence, then the last scope completed,
/// the same way. Zero names nothing yet. A read while the queue moves may pair one scope's label with another's
/// sequence; a stalled queue's words stand still.</para>
/// <para>Each command buffer's open scopes are a stack, because a scope's close writes the scope its open named. A
/// command buffer begun again forgets the scopes an abandoned recording left open (<see cref="Reset"/>), and an emptied
/// stack is let go, so what is held is bounded by the scopes open at once.</para>
/// </summary>
public sealed class GpuQueueBreadcrumbs : IDisposable {
    /// <summary>The bytes the breadcrumb buffer must hold: four 32-bit words.</summary>
    public const ulong SizeBytes = 16UL;
    /// <summary>Gets the name a breadcrumb buffer is created and counted under.</summary>
    public static GpuObjectName BufferName => new(owner: "device", part: "breadcrumbs");

    private const uint BeganOffset = 0U;
    private const uint CompletedOffset = 8U;

    private readonly IGpuReadbackBuffer m_buffer;
    private readonly IGpuBreadcrumbWriter m_writer;
    private readonly GpuLabelTable m_labels;
    private readonly string m_queue;
    private readonly string m_source;
    // Every instance not yet disposed, for DescribeLive.
    private static readonly List<GpuQueueBreadcrumbs> Live = [];

    private readonly Lock m_gate = new();
    private readonly Dictionary<nint, Stack<(uint Label, uint Sequence)>> m_open = [];
    private readonly Stack<Stack<(uint Label, uint Sequence)>> m_spare = [];
    private readonly IDisposable m_witness;
    private uint m_sequence;
    private bool m_disposed;

    /// <summary>Initializes a new instance of the <see cref="GpuQueueBreadcrumbs"/> class over a buffer the queue writes
    /// and the host reads, and registers its report with every thread's stalled fence wait.</summary>
    /// <param name="queue">The queue's name in the report, such as <c>d3d12 direct</c>.</param>
    /// <param name="source">The diagnostics source the report goes to: the backend's library.</param>
    /// <param name="buffer">The breadcrumb buffer, at least <see cref="SizeBytes"/> long, readable while the queue writes
    /// it; ownership moves to the new instance.</param>
    /// <param name="writer">The backend's breadcrumb writes.</param>
    /// <param name="labels">The device's label numbers, which other markers of the device may share.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="buffer"/> is shorter than
    /// <see cref="SizeBytes"/>.</exception>
    public GpuQueueBreadcrumbs(string queue, string source, IGpuReadbackBuffer buffer, IGpuBreadcrumbWriter writer, GpuLabelTable labels) {
        ArgumentNullException.ThrowIfNull(argument: queue);
        ArgumentNullException.ThrowIfNull(argument: source);
        ArgumentNullException.ThrowIfNull(argument: buffer);
        ArgumentNullException.ThrowIfNull(argument: writer);
        ArgumentNullException.ThrowIfNull(argument: labels);
        ArgumentOutOfRangeException.ThrowIfLessThan(other: SizeBytes, value: buffer.SizeBytes);

        m_buffer = buffer;
        m_writer = writer;
        m_labels = labels;
        m_queue = queue;
        m_source = source;
        m_witness = GpuFenceWait.Witness(everyThread: true, report: Report);
        lock (Live) { Live.Add(item: this); }
    }

    /// <summary>Reads every live queue's breadcrumbs (<see cref="Describe"/>), for a report about GPU work no thread is
    /// waiting on, such as a submission polled until it completes.</summary>
    /// <returns>One line a queue, space-separated, or <see langword="null"/> when no device keeps breadcrumbs.</returns>
    public static string? DescribeLive() {
        GpuQueueBreadcrumbs[] live;

        lock (Live) {
            if (Live.Count == 0) { return null; }
            live = [.. Live];
        }

        return string.Join(separator: ' ', values: live.Select(selector: static breadcrumbs => breadcrumbs.Describe()));
    }

    /// <summary>Forgets the scopes a command buffer's earlier recording left open; its recorder calls it as the command
    /// buffer begins.</summary>
    /// <param name="commandBuffer">The command buffer.</param>
    public void Reset(nint commandBuffer) {
        lock (m_gate) {
            if (m_open.Remove(key: commandBuffer, value: out var stack)) { Spare(stack: stack); }
        }
    }
    /// <summary>Marks a scope opening: records its write of the last scope begun, and keeps it open on the command
    /// buffer for its close.</summary>
    /// <param name="commandBuffer">The command buffer being recorded.</param>
    /// <param name="label">The scope's label.</param>
    public void Open(nint commandBuffer, string label) {
        var number = m_labels.Number(label: label);
        uint sequence;

        lock (m_gate) {
            if (m_disposed) { return; }
            sequence = ++m_sequence;
            if (!m_open.TryGetValue(key: commandBuffer, value: out var stack)) {
                stack = (m_spare.TryPop(result: out var spare) ? spare : new Stack<(uint Label, uint Sequence)>());
                m_open.Add(key: commandBuffer, value: stack);
            }
            stack.Push(item: (number, sequence));
        }
        m_writer.Write(buffer: m_buffer.BufferHandle, commandBuffer: commandBuffer, label: number, offsetBytes: BeganOffset, point: GpuBreadcrumbPoint.Began, sequence: sequence);
    }
    /// <summary>Marks the command buffer's innermost open scope closing: records its write of the last scope completed. A
    /// close with no scope open records nothing.</summary>
    /// <param name="commandBuffer">The command buffer being recorded.</param>
    public void Close(nint commandBuffer) {
        (uint Label, uint Sequence) scope;

        lock (m_gate) {
            if (m_disposed || !m_open.TryGetValue(key: commandBuffer, value: out var stack) || !stack.TryPop(result: out scope)) { return; }
            if (stack.Count == 0) {
                _ = m_open.Remove(key: commandBuffer);
                Spare(stack: stack);
            }
        }
        m_writer.Write(buffer: m_buffer.BufferHandle, commandBuffer: commandBuffer, label: scope.Label, offsetBytes: CompletedOffset, point: GpuBreadcrumbPoint.Completed, sequence: scope.Sequence);
    }
    /// <summary>Reads the buffer and names the last scope the queue began and the last it completed, each with its
    /// sequence, and how many scopes have been recorded: equal sequences mean nothing begun is still running; otherwise
    /// the work after the completed scope, up to the begun one, has not completed.</summary>
    /// <returns>One line.</returns>
    public string Describe() {
        Span<uint> words = stackalloc uint[4];
        uint recorded;

        lock (m_gate) {
            if (m_disposed) { return $"[gpu: queue {m_queue} breadcrumbs released with their device]"; }
            m_buffer.Read(destination: MemoryMarshal.AsBytes(span: words));
            recorded = m_sequence;
        }

        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"[gpu: queue {m_queue} began {Scope(label: words[0], sequence: words[1])} completed {Scope(label: words[2], sequence: words[3])}; {recorded} scopes recorded]");
    }
    /// <inheritdoc/>
    public void Dispose() {
        lock (m_gate) {
            if (m_disposed) { return; }
            m_disposed = true;
            m_open.Clear();
            m_spare.Clear();
        }
        lock (Live) { _ = Live.Remove(item: this); }
        m_witness.Dispose();
        m_buffer.Dispose();
    }

    private string Scope(uint label, uint sequence) => ((label == 0U)
        ? "nothing"
        : string.Create(provider: CultureInfo.InvariantCulture, handler: $"'{(m_labels.Label(number: label) ?? $"unknown label {label}")}' #{sequence}"));
    private void Report() => EngineDiagnostics.For(source: m_source)?.WriteLine(value: Describe());
    // Keeps an emptied stack for the next command buffer's scopes, so recording a frame allocates none.
    private void Spare(Stack<(uint Label, uint Sequence)> stack) {
        stack.Clear();
        m_spare.Push(item: stack);
    }
}
