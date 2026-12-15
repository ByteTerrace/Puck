using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.DirectX.Apis;
using Puck.DirectX.Interop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.Security;
using Windows.Win32.System.Com;

namespace Puck.DirectX;

/// <summary>
/// Implements <see cref="IGpuQueueSubmitter"/> for Direct3D 12. Each <c>commandBufferHandle</c> in the span is
/// a GCHandle token pointing to a <see cref="DirectXCommandBufferState"/>; the underlying command list is
/// extracted and passed to <c>ExecuteCommandLists</c>. <see cref="SubmitAndWait"/> additionally calls
/// <see cref="IGpuDeviceContext.WaitIdle"/> on the device context. A submission fence is an
/// <c>ID3D12Fence</c> + event pair signaled on the queue right after the fenced execute. An external wait is an
/// <c>ID3D12CommandQueue::Wait</c> issued immediately before the next submission's execute, so that submission and every
/// later one on the queue wait for the shared fence on the GPU. While a batch is open a submission joins the shared
/// <see cref="GpuSubmissionBatch{TEntry}"/>, whose lists reach the queue in one <c>ExecuteCommandLists</c> a hand-over,
/// each followed by its owner fence's signal; a fenced submission whose category answers from its own signal
/// (<see cref="GpuQueueWork.OwnsSignal"/>: a background job's, an upload's), deferred ahead of other work, takes a
/// hand-over of its own, so its signal sits between the two.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe class DirectXGpuQueueSubmitter : IGpuQueueSubmitter {
    private readonly DirectXDeviceContext m_deviceContext;
    private readonly List<GpuExternalWait> m_externalWaits = [];
    private readonly Batch m_batch;
    // The drain a fence whose signal was refused runs behind the lists already executed (DirectXGpuSubmissionFence.Arm).
    private readonly Action m_drainQueue;
    private DirectXQueueTimeline? m_timeline;

    /// <inheritdoc/>
    /// <remarks>Created on its first read, on whichever thread reads it first (a retirement poll beside the frame
    /// included), under a hold on the device (<see cref="DirectXDeviceContext.HoldDevice"/>).</remarks>
    public GpuQueueTimeline Timeline => (Volatile.Read(location: ref m_timeline) ?? CreateTimeline());

    // Creates the timeline and publishes it while the device is held, so the release, which closes the creation gate
    // before it releases the timeline (ReleaseTimeline), finds every timeline made on the device it frees. A racing first
    // read keeps the one published first.
    private DirectXQueueTimeline CreateTimeline() {
        using var hold = m_deviceContext.HoldDevice();
        var created = new DirectXQueueTimeline(context: m_deviceContext, device: hold.Device);
        var raced = Interlocked.CompareExchange(comparand: null, location1: ref m_timeline, value: created);

        if (raced is null) {
            return created;
        }

        created.Dispose();

        return raced;
    }
    internal GpuBufferMappings<DirectXTileMapping> TileMappings { get; private set; }
    private GpuBufferMappings<DirectXTileMapping> CreateMappings() => new(() => Timeline, (changes, _) => IssueTiles(changes));

    // Updates are ordered by the direct queue. Only a release needs a checkpoint behind them.
    private ulong? IssueTiles(ReadOnlySpan<(nint Buffer, DirectXTileMapping[] Bindings)> changes) {
        var calls = DirectXDeviceCommandCalls.Of(deviceContext: m_deviceContext);
        var queue = (ID3D12CommandQueue*)m_deviceContext.SubmissionQueueHandle;
        foreach (var (buffer, updates) in changes) {
            foreach (var update in updates) { calls.UpdateTileMappings(queue, (ID3D12Resource*)buffer, update); }
        }
        return null;
    }

    // A recreated context must never reuse its previous device's completion values.
    internal void ReleaseTimeline() {
        TileMappings.Close();
        TileMappings = CreateMappings();
        Interlocked.Exchange(location1: ref m_timeline, value: null)?.Dispose();
    }

    /// <summary>Initializes a new instance of the <see cref="DirectXGpuQueueSubmitter"/> class, submitting to the
    /// context's direct command queue.</summary>
    /// <param name="deviceContext">The device context whose queue receives the submissions; it owns the submitter.</param>
    public DirectXGpuQueueSubmitter(DirectXDeviceContext deviceContext) {
        m_deviceContext = deviceContext;
        TileMappings = CreateMappings();
        m_batch = new Batch(submitter: this);
        m_drainQueue = deviceContext.WaitIdle;
    }

    /// <inheritdoc/>
    /// <remarks>Takes a <see cref="DirectXSharedFence"/> or a <see cref="DirectXExportableFence"/> of this
    /// device. A wait still outstanding splits an open batch, since <c>ID3D12CommandQueue::Wait</c> holds everything after
    /// it on the queue.</remarks>
    public void AddExternalWait(GpuExternalWait wait) {
        ArgumentOutOfRangeException.ThrowIfZero(wait.Value);

        if (wait.Fence is not (DirectXSharedFence or DirectXExportableFence)) {
            throw new ArgumentException(
                message: $"A Direct3D 12 submission waits only on a Direct3D 12 fence, not a {(wait.Fence?.GetType().Name ?? "null")}.",
                paramName: nameof(wait)
            );
        }

        if (GpuQueueWork.Process.Waits(reached: wait.IsReached)) { return; }
        // A wait belongs after earlier submissions, never before a producer that may signal it.
        m_batch.Split(cause: GpuQueueCause.ExternalWait);

        m_externalWaits.Add(item: wait);
    }
    /// <inheritdoc/>
    public void Submit(ReadOnlySpan<nint> commandBufferHandles) {
        if (m_batch.TryDefer(entries: commandBufferHandles, fence: null, lists: commandBufferHandles.Length)) { return; }
        Execute(cause: GpuQueueCause.Unbatched, commandBufferHandles: commandBufferHandles);
    }
    /// <inheritdoc/>
    public void Submit(ReadOnlySpan<nint> commandBufferHandles, IGpuSubmissionFence fence) {
        var native = ((DirectXGpuSubmissionFence)fence);

        if (m_batch.TryDefer(entries: commandBufferHandles, fence: native, lists: commandBufferHandles.Length)) { return; }
        try {
            Execute(cause: GpuQueueCause.Unbatched, commandBufferHandles: commandBufferHandles);
        } catch {
            // External waits precede ExecuteCommandLists. A refused wait leaves the submission off the queue.
            native.Abandon();

            throw;
        }
        native.Arm(commandQueue: ((ID3D12CommandQueue*)m_deviceContext.SubmissionQueueHandle), drainQueue: m_drainQueue);
    }
    /// <inheritdoc/>
    public void SubmitAndWait(ReadOnlySpan<nint> commandBufferHandles) {
        m_batch.Split(cause: GpuQueueCause.Drain);
        Execute(cause: GpuQueueCause.Drain, commandBufferHandles: commandBufferHandles);
        m_deviceContext.WaitIdle();
    }
    /// <inheritdoc/>
    public void BeginBatch() => m_batch.Begin();
    /// <inheritdoc/>
    public void FlushBatch() => m_batch.Flush();
    /// <summary>Hands the deferred submissions to the queue and keeps the batch open
    /// (<see cref="GpuSubmissionBatch.Split"/>). Every read of the context's queue handle
    /// (<see cref="DirectXDeviceContext.CommandQueueHandle"/>) calls it.</summary>
    internal void Split() => m_batch.Split(cause: GpuQueueCause.QueueDoor);
    /// <inheritdoc/>
    public IGpuSubmissionFence CreateSubmissionFence(GpuObjectName name = default) {
        // The queue submitter is not behind the services' door, so its one creation holds the device itself.
        using var hold = m_deviceContext.HoldDevice();

        return new DirectXGpuSubmissionFence(device: hold.Device, name: name);
    }

    // Counts the execute it makes; a batch's hand-off is counted by the batch and passes no cause.
    private void Execute(ReadOnlySpan<nint> commandBufferHandles, GpuQueueCause? cause) {
        var queue = ((ID3D12CommandQueue*)m_deviceContext.SubmissionQueueHandle);

        if (commandBufferHandles.IsEmpty) {
            return;
        }
        if (cause is { } counted) { GpuQueueWork.Process.Execute(cause: counted, lists: commandBufferHandles.Length); }

        if (m_externalWaits.Count != 0) {
            var calls = DirectXDeviceCommandCalls.Of(deviceContext: m_deviceContext);

            // The list is spent even when a wait fails, so a device loss never carries a lost device's fence onward.
            try {
                foreach (var wait in m_externalWaits) {
                    DirectXCommandCalls.QueueWait(
                        calls: calls,
                        fence: ((ID3D12Fence*)((wait.Fence is DirectXSharedFence opened)
                            ? opened.FenceHandle
                            : ((DirectXExportableFence)wait.Fence).FenceHandle)),
                        queue: queue,
                        value: wait.Value
                    );
                }
            } finally {
                m_externalWaits.Clear();
            }
        }

        var lists = stackalloc ID3D12CommandList*[commandBufferHandles.Length];

        for (var i = 0; (i < commandBufferHandles.Length); i++) {
            var state = ((DirectXCommandBufferState)GCHandle.FromIntPtr(value: commandBufferHandles[i]).Target!);

            lists[i] = ((ID3D12CommandList*)state.CommandList);
        }

        queue->ExecuteCommandLists(
            NumCommandLists: ((uint)commandBufferHandles.Length),
            ppCommandLists: lists
        );
    }

    // The deferred command lists reach the queue in one ExecuteCommandLists, behind any external waits, with the owner's
    // signal queued right after them.
    private sealed class Batch(DirectXGpuQueueSubmitter submitter) : GpuSubmissionBatch<nint> {
        protected override GpuBufferMappings Mappings => submitter.TileMappings;
        protected override void Submit(ReadOnlySpan<nint> entries, GpuBatchedSubmissionFence? owner) {
            submitter.Execute(cause: null, commandBufferHandles: entries);
            ((DirectXGpuSubmissionFence?)owner)?.Arm(commandQueue: ((ID3D12CommandQueue*)submitter.m_deviceContext.SubmissionQueueHandle), drainQueue: submitter.m_drainQueue);
        }
    }
}

/// <summary>
/// The Direct3D 12 <see cref="IGpuSubmissionFence"/>: a monotonic <c>ID3D12Fence</c> + auto-reset event (the same
/// pair <c>DirectXDeviceContext.WaitIdle</c> uses), signaled on the queue right after the fenced execute. A drained fence
/// is replaced before its next value could equal the device-loss sentinel <c>UINT64_MAX</c>. Its batch and alias states
/// are the shared <see cref="GpuBatchedSubmissionFence"/>'s.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe class DirectXGpuSubmissionFence : GpuBatchedSubmissionFence {
    // The device the fence is on; the context owns it, and a removal is read from it.
    private readonly nint m_device;

    /// <summary>How long the shared watcher sleeps between reads of the fence while the device refuses to register its
    /// watch event: a millisecond, the system timer's granularity.</summary>
    private static readonly TimeSpan RefusedWatchPoll = TimeSpan.FromMilliseconds(value: 1);

    private nint m_fence;
    private HANDLE m_fenceEvent;
    // The shared watcher's own event (WaitNativeFor), apart from the one the submitting thread's Wait blocks on, so the
    // two never consume each other's set. Only the watcher reads it while the fence is watched.
    private HANDLE m_watchEvent;
    private ulong m_nextValue = 1UL;
    private ulong m_pendingValue; // 0 = no submission outstanding
    // The pending value the watch event is registered for, or 0. Written by the watcher; reset at drain, after the
    // watcher was withdrawn.
    private ulong m_watchedValue;

    /// <summary>Creates a reusable submission fence on the caller-owned device.</summary>
    /// <param name="device">The device, retained by the caller until the fence is disposed.</param>
    /// <param name="name">The owner and slot whose submission the fence covers.</param>
    /// <exception cref="DirectXException">An event could not be created.</exception>
    public DirectXGpuSubmissionFence(ID3D12Device* device, GpuObjectName name = default) : base(name) {
        m_device = ((nint)device);
        Renew();
        m_fenceEvent = CreateAutoResetEvent();
        m_watchEvent = CreateAutoResetEvent();

        if (m_fenceEvent.IsNull || m_watchEvent.IsNull) {
            var result = Marshal.GetHRForLastWin32Error();

            DisposeNative();

            throw new DirectXException(
                operation: "CreateEventW",
                result: result
            );
        }
    }

    private static HANDLE CreateAutoResetEvent() => PInvoke.CreateEvent(
        bInitialState: false,
        bManualReset: false,
        lpEventAttributes: ((SECURITY_ATTRIBUTES*)null),
        lpName: default(PCWSTR)
    );

    /// <summary>Queues a signal for the just-executed submission, and arms the fence only once the signal is on the queue;
    /// the caller must have drained any prior one first, or the submission is the one its batch deferred. The lists are
    /// already executed, so a refused signal cannot leave the fence reading drained: the queue is drained behind them and
    /// the fence marked run, or, when that drain fails too, marked faulted with the drain's failure. The signal's failure
    /// is rethrown either way.</summary>
    /// <param name="commandQueue">The queue the submission was executed on.</param>
    /// <param name="drainQueue">Blocks until the queue has finished everything executed on it (the device context's
    /// <see cref="IGpuDeviceContext.WaitIdle"/>).</param>
    /// <exception cref="InvalidOperationException">A submission is outstanding.</exception>
    public void Arm(ID3D12CommandQueue* commandQueue, Action drainQueue) =>
        ArmBehind(
            drainQueue: drainQueue,
            queueSignal: static signal => signal.Fence.Signal(commandQueue: ((ID3D12CommandQueue*)signal.Queue)),
            state: (Fence: this, Queue: ((nint)commandQueue))
        );

    // Queues the next value's signal; the value becomes the pending one only once the call returned.
    private void Signal(ID3D12CommandQueue* commandQueue) {
        // Also retries a renewal that failed after the preceding Wait drained the old native fence.
        if (m_nextValue == ulong.MaxValue) { Renew(); }
        m_pendingValue = DirectXCommandCalls.SignalNext(
            calls: new DirectXDeviceCommandCalls(device: ((ID3D12Device*)m_device)),
            fence: ((ID3D12Fence*)m_fence),
            next: ref m_nextValue,
            queue: commandQueue
        );
    }

    /// <summary>Marks the submission abandoned once its execute failed before reaching the queue
    /// (<see cref="GpuBatchedSubmissionFence.MarkAbandoned"/>).</summary>
    /// <exception cref="InvalidOperationException">A submission is outstanding.</exception>
    internal void Abandon() => MarkAbandoned();

    /// <inheritdoc/>
    /// <remarks>Reads <c>ID3D12Fence::GetCompletedValue</c>. A removed device reports <c>UINT64_MAX</c>, a value this
    /// fence never signals, which surfaces as <see cref="DeviceLostException"/>.</remarks>
    protected override bool NativeSignaled() {
        var completed = ((ID3D12Fence*)m_fence)->GetCompletedValue();

        if (completed == ulong.MaxValue) {
            var reason = new DirectXDeviceCommandCalls(device: ((ID3D12Device*)m_device)).DeviceRemovedReason();

            throw new DeviceLostException(
                message: $"ID3D12Fence::GetCompletedValue reported a removed device (reason 0x{reason.Value:X8}).",
                reasonCode: reason.Value
            );
        }

        return (completed >= m_pendingValue);
    }
    /// <inheritdoc/>
    protected override void WaitNative() => DirectXCommandCalls.Wait(
        calls: new DirectXDeviceCommandCalls(device: ((ID3D12Device*)m_device)),
        fence: ((ID3D12Fence*)m_fence),
        fenceEvent: m_fenceEvent,
        value: m_pendingValue
    );
    /// <inheritdoc/>
    /// <remarks>Asks <c>ID3D12Fence::SetEventOnCompletion</c> with the event's own handle, which the fence sets when it
    /// reaches the pending value, at once when it already has, and when the device is removed. A refused call leaves
    /// the fence to the shared watcher.</remarks>
    protected override bool TrySignalNative(EventWaitHandle signal) =>
        new DirectXDeviceCommandCalls(device: ((ID3D12Device*)m_device)).SetEventOnCompletion(
            fence: ((ID3D12Fence*)m_fence),
            fenceEvent: ((HANDLE)signal.SafeWaitHandle.DangerousGetHandle()),
            value: m_pendingValue
        ).Succeeded;
    /// <inheritdoc/>
    /// <remarks>Reads <c>ID3D12Fence::GetCompletedValue</c>, which is free-threaded, and otherwise registers the fence's
    /// watch event for the pending value (once per value) and sleeps on it for the slice. While the device keeps refusing
    /// the registration it sleeps <see cref="RefusedWatchPoll"/> instead and reads the value again: a bounded poll at the
    /// timer's granularity, only while registration fails.</remarks>
    protected override bool WaitNativeFor(TimeSpan slice) {
        if (NativeSignaled()) {
            return true;
        }

        var sleep = RefusedWatchPoll;

        if (m_watchedValue == m_pendingValue) {
            sleep = slice;
        } else if (new DirectXDeviceCommandCalls(device: ((ID3D12Device*)m_device)).SetEventOnCompletion(
            fence: ((ID3D12Fence*)m_fence),
            fenceEvent: m_watchEvent,
            value: m_pendingValue
        ).Succeeded) {
            m_watchedValue = m_pendingValue;
            sleep = slice;
        }

        DirectXCommandCalls.Sleep(fenceEvent: m_watchEvent, slice: sleep);

        return NativeSignaled();
    }
    /// <inheritdoc/>
    protected override void DrainNative() {
        m_pendingValue = 0UL;
        m_watchedValue = 0UL;
        if (m_nextValue == ulong.MaxValue) { Renew(); }
    }
    /// <inheritdoc/>
    protected override void DisposeNative() {
        if (0 != m_fence) {
            _ = ((IUnknown*)m_fence)->Release();
            m_fence = 0;
        }

        if (!m_fenceEvent.IsNull) {
            _ = PInvoke.CloseHandle(hObject: m_fenceEvent);
            m_fenceEvent = HANDLE.Null;
        }
        if (!m_watchEvent.IsNull) {
            _ = PInvoke.CloseHandle(hObject: m_watchEvent);
            m_watchEvent = HANDLE.Null;
        }

        m_pendingValue = 0UL;
        m_watchedValue = 0UL;
    }

    // Only called with no submission outstanding. Create before releasing the old fence, so failed allocation leaves
    // a valid, drained object; the old completion value can never satisfy a submission in the new sequence.
    private void Renew() {
        ((ID3D12Device*)m_device)->CreateFence(Flags: default, InitialValue: 0, ppFence: out ID3D12Fence* fence);
        if (m_fence != 0) { _ = ((IUnknown*)m_fence)->Release(); }
        m_fence = (nint)fence;
        m_nextValue = 1;
    }
}
