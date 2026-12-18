using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Puck.Abstractions;
using Puck.Abstractions.Waiting;
using Puck.Platform.Audio;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux.Audio;

/// <summary>
/// The Linux <see cref="IAudioRenderDeviceFactory"/>: opens a PipeWire playback stream, which the session manager links to
/// the default sink. A machine without libpipewire, or without a PipeWire server to connect to, declines with a reason
/// (never a throw); the consumer's rebind loop retries above this seam.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class PipeWireAudioRenderDeviceFactory : IAudioRenderDeviceFactory {
    private readonly string? m_remote;

    /// <summary>Initializes a factory over the user's PipeWire server.</summary>
    public PipeWireAudioRenderDeviceFactory() : this(remote: null) { }

    /// <summary>Initializes a factory over the named PipeWire remote (the server socket's name, <c>pipewire-0</c> when
    /// <see langword="null"/>).</summary>
    /// <param name="remote">The remote's name, or <see langword="null"/> for the user's server.</param>
    internal PipeWireAudioRenderDeviceFactory(string? remote) {
        m_remote = remote;
    }

    /// <inheritdoc/>
    public IAudioRenderDevice? TryOpen(int sampleRate, int maxQuantumFrames, AudioRenderFill fill, out string reason) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: maxQuantumFrames);
        ArgumentNullException.ThrowIfNull(argument: fill);

        if (!PipeWireLibrary.TryInitialize(reason: out reason)) {
            return null;
        }

        try {
            return new PipeWireAudioRenderDevice(fill: fill, maxQuantumFrames: maxQuantumFrames, remote: m_remote, sampleRate: sampleRate);
        } catch (Exception exception) {
            reason = $"the PipeWire stream could not be opened: {exception.Message}";

            return null;
        }
    }
}
/// <summary>Loads libpipewire once per process and initializes it (<c>pw_init</c>), or records why it cannot.</summary>
[SupportedOSPlatform("linux")]
internal static class PipeWireLibrary {
    private static readonly Lock SyncRoot = new();

    private static string? Failure;
    private static bool Initialized;

    /// <summary>Gets whether libpipewire is loaded and initialized, loading it on the first call.</summary>
    /// <param name="reason">Why the library is unavailable; empty when it is.</param>
    /// <returns>Whether the library is available.</returns>
    public static unsafe bool TryInitialize(out string reason) {
        lock (SyncRoot) {
            if (!Initialized && (Failure is null)) {
                if (NativeLibrary.TryLoad(handle: out _, libraryPath: PipeWire.Library)) {
                    PipeWire.pw_init(argc: null, argv: null);
                    Initialized = true;
                    EngineDiagnostics.For(source: "Puck.Platform.Linux")?.WriteLine(value: $"[audio] libpipewire {Marshal.PtrToStringUTF8(ptr: ((nint)PipeWire.pw_get_library_version()))}");
                } else {
                    Failure = $"the PipeWire client library ({PipeWire.Library}) is not installed";
                }
            }

            reason = (Failure ?? "");

            return Initialized;
        }
    }
}
// The PipeWire render device: one playback pw_stream on a pw_main_loop that the device's own thread runs, so every
// stream event, the process event included, arrives on that thread (a stream connected without PW_STREAM_FLAG_RT_PROCESS
// runs its node on the main loop, asynchronously: pipewire src/pipewire/stream.c). The stream offers one format, OUR
// interleaved stereo s16 at the caller's rate, and the stream's converter adapts it to the sink: on a 48 kHz graph the
// convert is the plain widen to float. node.latency asks the graph for a quantum of maxQuantumFrames. Per process event
// the thread dequeues a buffer, fills the frames the graph requested through the fill callback in ≤maxQuantumFrames
// quanta, writing DIRECTLY into the buffer's mapping (zero copies, zero steady-state allocation), and queues it. The
// session manager relinks the stream when the default sink changes; a stream error or a lost server parks the pump on
// Fault, and the owner disposes and reopens. The thread owns every native object: it creates them, runs the loop, and
// destroys them when the loop ends; Dispose only asks the loop to quit and joins the thread.
[SupportedOSPlatform("linux")]
internal sealed unsafe class PipeWireAudioRenderDevice : IAudioRenderDevice {
    // The bytes of one interleaved stereo s16 frame.
    internal const int FrameBytes = (2 * sizeof(short));

    // The longest a dispose, or a failed initialization, waits for the render thread to leave.
    private static readonly TimeSpan JoinBudget = TimeSpan.FromSeconds(value: 2);
    private static readonly WaitReason InitReason = new(Subsystem: "audio", WaitsFor: "the render thread to connect its PipeWire stream");
    private static readonly WaitReason JoinReason = new(Subsystem: "audio", WaitsFor: "the render thread to stop");

    private readonly AudioRenderFill m_fill;

    private readonly ManualResetEventSlim m_initDone = new(initialState: false);
    // Guards m_loop between the thread, which creates and destroys it, and Dispose, which asks it to quit.
    private readonly Lock m_loopGate = new();

    private readonly int m_maxQuantumFrames;
    private readonly string? m_remote;
    private readonly Thread m_thread;

    private int m_bufferFrames;
    private bool m_disposed;
    private PipeWire.StreamEvents* m_events;
    private string? m_fault;
    private long m_fillFaults;
    private long m_framesDelivered;
    private string? m_initError;
    private nint m_loop;
    private GCHandle m_self;
    private volatile bool m_stop;
    private nint m_stream;

    [OffPool(reason: OffPoolReason.DedicatedThread)]
    public PipeWireAudioRenderDevice(int sampleRate, int maxQuantumFrames, AudioRenderFill fill, string? remote) {
        SampleRate = sampleRate;
        m_maxQuantumFrames = maxQuantumFrames;
        m_fill = fill;
        m_remote = remote;
        m_thread = new Thread(start: RenderThread) {
            IsBackground = true,
            Name = "pipewire-render",
        };
        m_thread.Start();
        // The stream's connection is this open's own work on the render thread, which sets the handshake however it
        // ends: it settles through the door.
        HostWaits.Settle(reason: in InitReason, signal: m_initDone, source: "Puck.Platform.Linux");

        if (m_initError is { } error) {
            m_stop = true;
            Join();
            m_initDone.Dispose();

            throw new InvalidOperationException(message: error);
        }
    }

    /// <inheritdoc/>
    public int SampleRate { get; }
    /// <inheritdoc/>
    /// <remarks>The frames the stream's buffers hold together, as the graph sized them: zero until they are added.</remarks>
    public int BufferFrames => Volatile.Read(location: ref m_bufferFrames);
    /// <inheritdoc/>
    public long FramesDelivered => Volatile.Read(location: ref m_framesDelivered);
    /// <inheritdoc/>
    public long FillFaults => Volatile.Read(location: ref m_fillFaults);
    /// <inheritdoc/>
    public string? Fault => Volatile.Read(location: ref m_fault);

    /// <inheritdoc/>
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        m_disposed = true;
        m_stop = true;

        lock (m_loopGate) {
            if (m_loop != 0) {
                // Thread-safe: it queues the quit on the loop and wakes it (pipewire src/pipewire/main-loop.c).
                _ = PipeWire.pw_main_loop_quit(loop: m_loop);
            }
        }

        Join();
        m_initDone.Dispose();
    }

    /// <summary>Fills one dequeued playback buffer: the frames the graph requested (a quantum when it names none), no
    /// more than the buffer holds, through <paramref name="fill"/> in quanta of at most
    /// <paramref name="maxQuantumFrames"/>, then marks them its valid chunk. A quantum whose fill throws renders silent
    /// and counts on <paramref name="fillFaults"/>.</summary>
    /// <param name="buffer">The dequeued buffer.</param>
    /// <param name="maxQuantumFrames">The largest quantum one fill call receives.</param>
    /// <param name="fill">The quantum fill callback.</param>
    /// <param name="fillFaults">The count of fill calls that threw.</param>
    /// <returns>The frames written.</returns>
    internal static int FillBuffer(PipeWire.Buffer* buffer, int maxQuantumFrames, AudioRenderFill fill, ref long fillFaults) {
        var spaBuffer = buffer->SpaBuffer;

        if ((spaBuffer is null) || (spaBuffer->DataCount == 0)) {
            return 0;
        }

        var data = spaBuffer->Datas;

        if ((data->Data is null) || (data->Chunk is null)) {
            return 0;
        }

        var capacity = ((int)(data->MaxSize / FrameBytes));
        var frames = ((buffer->Requested == 0) ? Math.Min(val1: capacity, val2: maxQuantumFrames) : ((int)Math.Min(val1: ((ulong)capacity), val2: buffer->Requested)));
        var samples = ((short*)data->Data);

        for (var done = 0; (done < frames);) {
            var quantum = Math.Min(val1: (frames - done), val2: maxQuantumFrames);
            var span = new Span<short>(length: (2 * quantum), pointer: (samples + (2 * done)));

            try {
                fill(interleavedStereo: span);
            } catch {
                // The fill callback is world code; a defect there degrades to a silent quantum, never a dead stream
                // ("plays silent, never crashes").
                span.Clear();
                Volatile.Write(location: ref fillFaults, value: (fillFaults + 1));
            }

            done += quantum;
        }

        data->Chunk->Offset = 0;
        data->Chunk->Stride = FrameBytes;
        data->Chunk->Size = ((uint)(frames * FrameBytes));

        return frames;
    }

    // Joins the render thread, already told to stop, under the join budget; one that outlasts it is left to finish the
    // native call it is in, and named.
    private void Join() {
        if (HostWaits.Join(deadline: WaitDeadline.Synchronous(budget: JoinBudget), reason: in JoinReason, thread: m_thread) == WaitOutcome.DeadlinePassed) {
            EngineDiagnostics.For(source: "Puck.Platform.Linux")?.WriteLine(value: $"[audio: the render thread did not stop within {JoinBudget.TotalSeconds:0} s; it is left to finish its native call]");
        }
    }
    private void RenderThread() {
        try {
            Connect();
        } catch (Exception exception) {
            m_initError = exception.Message;
        } finally {
            m_initDone.Set();
        }

        if ((m_initError is null) && !m_stop) {
            var result = PipeWire.pw_main_loop_run(loop: m_loop);

            if ((result < 0) && !m_stop) {
                Park(fault: $"the PipeWire main loop stopped: {Marshal.GetPInvokeErrorMessage(error: -result)}");
            }
        }

        Close();
    }
    // Creates the loop and the stream and connects the stream, on the render thread; throws why it could not.
    private void Connect() {
        lock (m_loopGate) {
            m_loop = PipeWire.pw_main_loop_new(props: null);
        }

        if (m_loop == 0) {
            throw new InvalidOperationException(message: "pw_main_loop_new failed");
        }

        m_self = GCHandle.Alloc(value: this);
        m_events = ((PipeWire.StreamEvents*)NativeMemory.AllocZeroed(byteCount: ((nuint)sizeof(PipeWire.StreamEvents))));
        m_events->Version = PipeWire.StreamEventsVersion;
        m_events->StateChanged = &OnStateChanged;
        m_events->AddBuffer = &OnAddBuffer;
        m_events->RemoveBuffer = &OnRemoveBuffer;
        m_events->Process = &OnProcess;

        // The stream's properties, which pw_stream_new_simple takes ownership of: a game's playback stream, asking the
        // graph for a quantum of the largest fill quantum.
        var properties = NewProperties(entries: [
            ("media.type", "Audio"),
            ("media.category", "Playback"),
            ("media.role", "Game"),
            ("node.name", "puck-world"),
            ("node.latency", $"{m_maxQuantumFrames}/{SampleRate}"),
            ("application.name", "Puck"),
            ("remote.name", m_remote),
        ]);
        var name = Encoding.UTF8.GetBytes(s: "Puck world\0");

        fixed (byte* namePointer = name) {
            m_stream = PipeWire.pw_stream_new_simple(
                data: ((void*)GCHandle.ToIntPtr(value: m_self)),
                events: m_events,
                loop: PipeWire.pw_main_loop_get_loop(loop: m_loop),
                name: namePointer,
                props: properties
            );
        }

        if (m_stream == 0) {
            throw new InvalidOperationException(message: "pw_stream_new_simple failed");
        }

        var format = stackalloc uint[(PipeWire.StereoS16FormatBytes / sizeof(uint))];

        PipeWire.WriteStereoS16Format(destination: new Span<uint>(length: (PipeWire.StereoS16FormatBytes / sizeof(uint)), pointer: format), rate: ((uint)SampleRate));

        var parameter = ((void*)format);
        // Connecting reaches the server (pw_context_connect), so a machine with no server running fails here.
        var result = PipeWire.pw_stream_connect(
            direction: PipeWire.DirectionOutput,
            flags: PipeWire.StreamFlagAutoconnect | PipeWire.StreamFlagMapBuffers,
            parameterCount: 1,
            parameters: &parameter,
            stream: m_stream,
            targetId: PipeWire.IdAny
        );

        if (result < 0) {
            throw new InvalidOperationException(message: $"no PipeWire server answered ({Marshal.GetPInvokeErrorMessage(error: -result)})");
        }
    }
    // Destroys the stream (and its context) and the loop, and frees what the callbacks reach, on the render thread.
    private void Close() {
        if (m_stream != 0) {
            PipeWire.pw_stream_destroy(stream: m_stream);
            m_stream = 0;
        }

        lock (m_loopGate) {
            if (m_loop != 0) {
                PipeWire.pw_main_loop_destroy(loop: m_loop);
                m_loop = 0;
            }
        }

        if (m_events is not null) {
            NativeMemory.Free(ptr: m_events);
            m_events = null;
        }

        if (m_self.IsAllocated) {
            m_self.Free();
        }
    }
    // Parks the first fault and ends the loop, on the render thread.
    private void Park(string fault) {
        _ = Interlocked.CompareExchange(comparand: null, location1: ref m_fault, value: fault);

        if (m_loop != 0) {
            _ = PipeWire.pw_main_loop_quit(loop: m_loop);
        }
    }
    private static PipeWireAudioRenderDevice From(void* data) =>
        ((PipeWireAudioRenderDevice)GCHandle.FromIntPtr(value: ((nint)data)).Target!);
    // Builds a pw_properties from the entries with a value; the strings are copied, so they live only for the call.
    private static nint NewProperties(ReadOnlySpan<(string Key, string? Value)> entries) {
        var items = stackalloc PipeWire.DictItem[entries.Length];
        var strings = new List<nint>(capacity: (2 * entries.Length));
        var count = 0;

        try {
            foreach (var (key, value) in entries) {
                if (value is null) {
                    continue;
                }

                var keyPointer = Marshal.StringToCoTaskMemUTF8(s: key);
                var valuePointer = Marshal.StringToCoTaskMemUTF8(s: value);

                strings.Add(item: keyPointer);
                strings.Add(item: valuePointer);
                items[count++] = new PipeWire.DictItem { Key = ((byte*)keyPointer), Value = ((byte*)valuePointer) };
            }

            var dict = new PipeWire.Dict { Flags = 0, ItemCount = ((uint)count), Items = items };

            return PipeWire.pw_properties_new_dict(dict: &dict);
        } finally {
            foreach (var pointer in strings) {
                Marshal.FreeCoTaskMem(ptr: pointer);
            }
        }
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnStateChanged(void* data, int old, int state, byte* error) {
        try {
            var device = From(data: data);

            if (state == PipeWire.StreamStateError) {
                device.Park(fault: $"the PipeWire stream failed: {(Marshal.PtrToStringUTF8(ptr: ((nint)error)) ?? "no reason given")}");
            } else if ((state == PipeWire.StreamStateUnconnected) && (old != PipeWire.StreamStateUnconnected) && !device.m_stop) {
                device.Park(fault: "the PipeWire stream was disconnected");
            }
        } catch {
            // An exception must not unwind into libpipewire.
        }
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnAddBuffer(void* data, PipeWire.Buffer* buffer) {
        try {
            var device = From(data: data);

            _ = Interlocked.Add(location1: ref device.m_bufferFrames, value: FramesOf(buffer: buffer));
        } catch {
            // An exception must not unwind into libpipewire.
        }
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnRemoveBuffer(void* data, PipeWire.Buffer* buffer) {
        try {
            var device = From(data: data);

            _ = Interlocked.Add(location1: ref device.m_bufferFrames, value: -FramesOf(buffer: buffer));
        } catch {
            // An exception must not unwind into libpipewire.
        }
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnProcess(void* data) {
        try {
            var device = From(data: data);
            var buffer = PipeWire.pw_stream_dequeue_buffer(stream: device.m_stream);

            if (buffer is null) {
                return;
            }

            var frames = FillBuffer(buffer: buffer, fill: device.m_fill, fillFaults: ref device.m_fillFaults, maxQuantumFrames: device.m_maxQuantumFrames);

            _ = PipeWire.pw_stream_queue_buffer(buffer: buffer, stream: device.m_stream);
            Volatile.Write(location: ref device.m_framesDelivered, value: (device.m_framesDelivered + frames));
        } catch {
            // An exception must not unwind into libpipewire.
        }
    }
    private static int FramesOf(PipeWire.Buffer* buffer) =>
        (((buffer->SpaBuffer is null) || (buffer->SpaBuffer->DataCount == 0)) ? 0 : ((int)(buffer->SpaBuffer->Datas->MaxSize / FrameBytes)));
}
