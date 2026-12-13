using Puck.Abstractions.Waiting;
using Puck.Maths;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Puck.Input;
using Puck.Platform.Windows.Interop;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.System.Com;
using WinRT;

namespace Puck.Platform.Windows;

/// <summary>
/// A compositor-owned Windows Graphics Capture feed with two transports off the same free-threaded callback: a CPU
/// path (a cadence-gated staging readback, atomically published into a triple-buffer ring so the buffer returned by
/// TryCapture is never written by the producer) and, when GPU targets are attached, a zero-copy path that copies each
/// captured frame straight into a consumer-provisioned D3D12-shared texture on the capture adapter, in a slot the
/// consumer does not hold (<see cref="NativeImageGpuCaptureTargets.Slots"/>), signals the consumer's shared fence (or,
/// on a device that cannot open it, waits on the CPU), and publishes the slot with the value it signalled. The GPU path is the D3D12 render host's transport; the CPU path stays live (at a reduced cadence)
/// for the Vulkan host and the POST probe.
/// <para>
/// The captured display decides the frames' format and color space once, at open (<see cref="Output"/>,
/// <see cref="CaptureOutputOf"/>): an SDR display is captured in B8G8R8A8 sRGB, and an HDR display in half-float scRGB,
/// which keeps its luminance above SDR white where an 8-bit capture would clip it. Either rides the GPU path in shared
/// targets of its own format, which the copy preserves, so an HDR capture's scRGB frames reach the consumer's device to
/// convert there (<see cref="NativeImageGpuCaptureTargets.Format"/>). An HDR toggle, a move to a display that differs in it, or failed display
/// discovery ends the feed, with display checks on frame callbacks and background checks queued by consumer liveness
/// polls even when no frames arrive. Both read through a held DXGI factory (<see cref="Win32DisplayColorSpaceProbe"/>);
/// its consumer reopens it with the current display contract.
/// </para>
/// </summary>
[SupportedOSPlatform("windows10.0.19041")]
public sealed class Win32GraphicsCaptureFeed : INativeImageCaptureFeed {
    private const long DisposeTimeoutMilliseconds = 2000L;

    private static readonly WaitReason CallbacksReason = new(Subsystem: "capture", WaitsFor: "a graphics capture feed's frame callbacks to drain");
    private static readonly WaitReason StoppingReason = new(Subsystem: "capture", WaitsFor: "another dispose of a graphics capture feed to finish");
    private const int FramePoolBufferCount = 2;
    // MONITOR_DEFAULTTONEAREST: a window off every display is captured as the nearest one shows it.
    private const int MonitorDefaultToNearest = 2;
    private const long LivenessCheckIntervalMilliseconds = 100L;
    private const int MaximumDimension = 8192;
    private const long MaximumSourcePixels = 67_108_864L;
    private const int Running = 0;
    private const int Stopped = 2;
    private const int Stopping = 1;
    // The least time a feed keeps copying and reading back after its consumer last asked for a frame (TryCapture).
    private static readonly long ConsumerIdleTicks = Stopwatch.Frequency;

    private static readonly Guid GraphicsCaptureItemGuid = new(g: "79C3F95B-31F7-4EC2-A464-632EF5D30760");

    /// <summary>Returns the output a capture of a display reads: B8G8R8A8 in <see cref="DisplayColorSpace.Srgb"/> for an
    /// SDR display, and half-float RGBA in <see cref="DisplayColorSpace.ScRgb"/> for an HDR one, whichever HDR color space
    /// it presents in, since Windows Graphics Capture composes an HDR desktop in scRGB and hands it over in half floats
    /// alone.</summary>
    /// <param name="display">The color space the captured display presents in.</param>
    /// <returns>The format and color space of the captured frames.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="display"/> is not defined.</exception>
    public static DisplayOutput CaptureOutputOf(DisplayColorSpace display) => display switch {
        DisplayColorSpace.Srgb => DisplayOutput.Sdr(format: GpuPixelFormat.B8G8R8A8Unorm),
        DisplayColorSpace.Hdr10 or DisplayColorSpace.ScRgb => new DisplayOutput(
            ColorSpace: DisplayColorSpace.ScRgb,
            Format: DisplayOutput.HdrFormatOf(colorSpace: DisplayColorSpace.ScRgb)
        ),
        _ => throw new ArgumentOutOfRangeException(
            actualValue: display,
            message: "The display color space is not defined.",
            paramName: nameof(display)
        ),
    };
    /// <summary>Creates and starts a fully owned window feed, or returns false without retaining native resources.</summary>
    public static bool TryCreate(nint windowHandle, int width, int height, double refreshRateHz, [NotNullWhen(true)] out Win32GraphicsCaptureFeed? feed, long? adapterLuid = null) {
        return TryCreateCore(
            adapterLuid: adapterLuid,
            feed: out feed,
            height: height,
            refreshRateHz: refreshRateHz,
            targetHandle: windowHandle,
            targetKind: CaptureTargetKind.Window,
            width: width
        );
    }
    /// <summary>Creates and starts a fully owned monitor feed, or returns false without retaining native resources.</summary>
    /// <remarks><paramref name="openOutputs"/> supplies owned display enumerations and defaults to system DXGI.
    /// <paramref name="allocatePixels"/> supplies each buffer of the requested byte length and defaults to a GC array.
    /// Failed initialization releases the display enumeration even when buffer allocation fails.</remarks>
    public static bool TryCreateForMonitor(nint monitorHandle, int width, int height, double refreshRateHz, [NotNullWhen(true)] out Win32GraphicsCaptureFeed? feed, long? adapterLuid = null, Func<IDisplayAdapterOutputs?>? openOutputs = null, Func<int, byte[]>? allocatePixels = null) {
        return TryCreateCore(
            adapterLuid: adapterLuid,
            allocatePixels: allocatePixels,
            feed: out feed,
            height: height,
            openOutputs: openOutputs,
            refreshRateHz: refreshRateHz,
            targetHandle: monitorHandle,
            targetKind: CaptureTargetKind.Monitor,
            width: width
        );
    }

    private static bool TryCreateCore(CaptureTargetKind targetKind, nint targetHandle, int width, int height, double refreshRateHz, [NotNullWhen(true)] out Win32GraphicsCaptureFeed? feed, long? adapterLuid, Func<IDisplayAdapterOutputs?>? openOutputs = null, Func<int, byte[]>? allocatePixels = null) {
        feed = null;
        ValidateOutputExtent(
            height: height,
            width: width
        );
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: refreshRateHz);
        if (!double.IsFinite(d: refreshRateHz)) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(refreshRateHz),
                actualValue: refreshRateHz,
                message: "The refresh rate must be finite."
            );
        }

        if (targetHandle == 0) {
            return false;
        }

        try {
            feed = new Win32GraphicsCaptureFeed(
                adapterLuid: adapterLuid,
                allocatePixels: allocatePixels,
                height: height,
                openOutputs: openOutputs,
                refreshRateHz: refreshRateHz,
                targetHandle: targetHandle,
                targetKind: targetKind,
                width: width
            );
            if (feed.IsEnded) {
                feed.Dispose();
                feed = null;
                return false;
            }

            return true;
        } catch {
            feed?.Dispose();
            feed = null;
            return false;
        }
    }

    private readonly object m_callbackGate = new();

    private readonly TypedEventHandler<Direct3D11CaptureFramePool, object> m_frameArrivedHandler;

    private readonly object m_lifetimeGate = new();
    private readonly Lock m_livenessGate = new();

    private readonly uint m_ownerProcessId;
    private readonly uint m_ownerThreadId;

    private readonly Lock m_publicationGate = new();

    private readonly Win32CaptureDisplay m_display;
    private readonly Win32CaptureDisplayPoll m_displayPoll;
    private readonly Win32DisplayColorSpaceProbe m_displayProbe;
    private readonly long m_refreshPeriodTicks;
    private readonly TypedEventHandler<GraphicsCaptureItem, object> m_targetClosedHandler;
    private readonly nint m_targetHandle;
    private readonly int m_targetHeight;
    private readonly CaptureTargetKind m_targetKind;
    private readonly int m_targetWidth;

    private byte[] m_consumerPixels;
    private byte[] m_publishedPixels;
    private byte[] m_workingPixels;
    private int m_activeCallbacks;
    private GraphicsCaptureItem? m_captureItem;
    private GraphicsCaptureSession? m_captureSession;
    private long m_consumedRevision;
    private long m_lastConsumerTicks;
    private int m_cleanupQueued;
    private int m_cpuReadbackCounter;
    private Win32GraphicsCaptureDevice? m_device;
    private Direct3D11CaptureFramePool? m_framePool;
    private volatile GpuTargetSet? m_gpuTargets;
    private long m_gpuRevision;
    private bool m_hasFrame;
    private volatile bool m_isEnded;
    private long m_lastDisplayCheckTicks;
    private long m_lastLivenessCheckTicks;
    private long m_nextCaptureTicks;
    private long m_publishedRevision;
    private int m_sourceHeight;
    private int m_sourceWidth;

    private int m_state = Stopped;

    /// <inheritdoc/>
    public bool IsEnded {
        get {
            // GraphicsCaptureItem.Closed is the fast path, but Win32 destruction can precede that callback by an
            // unbounded compositor delay. Consumers poll this property, so also retire a window feed once its owner
            // window is gone. The HWND alone is unreliable — Win32 recycles handles — so the fallback also matches the
            // owning process/thread. A monitor target has no owner window; disconnect surfaces through
            // GraphicsCaptureItem.Closed, which latches m_isEnded. The display's color space is not read here: consumers
            // poll this on the render thread, so queue the check off-thread even when captured content stays still.
            if (m_isEnded) {
                return true;
            }

            lock (m_livenessGate) {
                if (m_isEnded) {
                    return true;
                }

                var now = Environment.TickCount64;

                if ((now - m_lastLivenessCheckTicks) >= LivenessCheckIntervalMilliseconds) {
                    m_lastLivenessCheckTicks = now;
                    if (!IsTargetAlive()) {
                        EndAndScheduleDispose();
                    } else {
                        m_displayPoll.Poll(milliseconds: now);
                    }
                }

                return m_isEnded;
            }
        }
    }
    /// <inheritdoc/>
    /// <remarks>Created with the feed over the handle it captures: a window feed's window
    /// (<see cref="Win32PassthroughWindow"/>), and a monitor feed's desktop (<see cref="Win32DesktopPassthrough"/>).</remarks>
    public ISourcePassthroughWindow? Window { get; }
    /// <inheritdoc/>
    public DisplayOutput Output => m_display.Output;
    /// <inheritdoc/>
    public int SourceWidth => Volatile.Read(location: ref m_sourceWidth);
    /// <inheritdoc/>
    public int SourceHeight => Volatile.Read(location: ref m_sourceHeight);
    /// <inheritdoc/>
    public long GpuRevision => Interlocked.Read(location: ref m_gpuRevision);
    /// <inheritdoc/>
    public SharedFenceOrder GpuFenceOrder => (m_gpuTargets?.Signal.Order ?? SharedFenceOrder.Pending);
    /// <inheritdoc/>
    public bool GpuTargetsOutdated {
        get {
            // A resize latches the new extent into m_source* under the callback gate; the attached set keeps its
            // creation extent, so a mismatch means GPU publishing has paused until a matching AttachGpuTargets.
            var targets = m_gpuTargets;

            return (
                (targets is not null) &&
                ((targets.Width != Volatile.Read(location: ref m_sourceWidth)) || (targets.Height != Volatile.Read(location: ref m_sourceHeight)))
            );
        }
    }

    /// <inheritdoc/>
    public void AttachGpuTargets(NativeImageGpuCaptureTargets targets) {
        ArgumentNullException.ThrowIfNull(argument: targets);

        if (targets.Format != Output.Format) {
            throw new ArgumentException(
                message: $"The capture's frames are {Output.Format}; its shared targets must be too, since a copy across formats is silently dropped, but they are {targets.Format}.",
                paramName: nameof(targets)
            );
        }

        var handles = targets.SharedTargetHandles;

        ArgumentNullException.ThrowIfNull(argument: handles);
        if (handles.Count < 2) {
            throw new ArgumentException(
                message: "At least two shared targets are required so the writer stays off the slot a consumer is sampling.",
                paramName: nameof(targets)
            );
        }
        ArgumentNullException.ThrowIfNull(argument: targets.Slots);
        ValidateOutputExtent(
            width: targets.Width,
            height: targets.Height
        );

        var device = (m_device ?? throw new ObjectDisposedException(objectName: nameof(Win32GraphicsCaptureFeed)));

        // Open every shared handle once, off the callback gate (the capture device is multithread-protected). A partial
        // failure releases what opened so no target leaks.
        var slotTextures = new nint[handles.Count];
        var opened = 0;

        try {
            for (; (opened < slotTextures.Length); opened++) {
                slotTextures[opened] = device.OpenSharedTarget(
                    sharedHandle: handles[opened],
                    expectedWidth: targets.Width,
                    expectedHeight: targets.Height
                );
            }
        } catch {
            for (var i = 0; (i < opened); i++) {
                Win32D3D11.Release(value: slotTextures[i]);
            }

            throw;
        }

        Win32D3D11CompletionSignal signal;

        try {
            signal = device.OpenSignal(sharedFenceHandle: targets.SharedFenceHandle);
        } catch {
            foreach (var texture in slotTextures) {
                Win32D3D11.Release(value: texture);
            }

            throw;
        }

        var newTargets = new GpuTargetSet(
            slotTextures: slotTextures,
            slots: targets.Slots,
            signal: signal,
            width: targets.Width,
            height: targets.Height,
            cpuReadbackDivisor: targets.CpuReadbackDivisor
        );
        GpuTargetSet? oldTargets;
        // The pump copies under m_callbackGate, so swapping the set there guarantees no in-flight copy references the
        // outgoing textures; the new set publishes through its own slots.
        lock (m_callbackGate) {
            oldTargets = m_gpuTargets;
            m_gpuTargets = newTargets;
            m_cpuReadbackCounter = 0;
        }

        ReleaseTargetSet(targets: oldTargets);
    }

    private bool IsTargetAlive() {
        if (m_targetKind == CaptureTargetKind.Monitor) {
            return !m_isEnded;
        }

        if (!User32.IsWindow(windowHandle: m_targetHandle)) {
            return false;
        }

        var threadId = User32.GetWindowThreadProcessId(
            processId: out var processId,
            windowHandle: m_targetHandle
        );

        return (
            (threadId == m_ownerThreadId) &&
            (processId == m_ownerProcessId)
        );
    }
    private nint MonitorHandle() => ((m_targetKind == CaptureTargetKind.Monitor)
        ? m_targetHandle
        : User32.MonitorFromWindow(flags: MonitorDefaultToNearest, windowHandle: m_targetHandle));

    [OffPool(reason: OffPoolReason.Io)]
    private Win32GraphicsCaptureFeed(CaptureTargetKind targetKind, nint targetHandle, int width, int height, double refreshRateHz, long? adapterLuid, Func<IDisplayAdapterOutputs?>? openOutputs, Func<int, byte[]>? allocatePixels) {
        m_targetHandle = targetHandle;
        m_targetHeight = height;
        m_targetKind = targetKind;
        m_targetWidth = width;
        m_lastConsumerTicks = Stopwatch.GetTimestamp();
        if (targetKind == CaptureTargetKind.Window) {
            m_ownerThreadId = User32.GetWindowThreadProcessId(
                processId: out m_ownerProcessId,
                windowHandle: targetHandle
            );
            Window = new Win32PassthroughWindow(windowHandle: targetHandle);
        } else {
            Window = new Win32DesktopPassthrough(
                monitorHandle: targetHandle,
                title: "Desktop"
            );
        }
        allocatePixels ??= static length => GC.AllocateUninitializedArray<byte>(length: length);
        m_displayProbe = ((openOutputs is null)
            ? Win32DisplayColorSpaceProbe.Dxgi()
            : new Win32DisplayColorSpaceProbe(openOutputs: openOutputs));
        try {
            m_display = new Win32CaptureDisplay(colorSpace: m_displayProbe.ColorSpaceOf(monitorHandle: MonitorHandle()));
            m_lastDisplayCheckTicks = Environment.TickCount64;
            m_displayPoll = new Win32CaptureDisplayPoll(
                check: CheckDisplayOnWorker,
                queue: static action => {
                    _ = ThreadPool.UnsafeQueueUserWorkItem(
                        callBack: static (Action check) => check(),
                        state: action,
                        preferLocal: false
                    );
                }
            );
            var outputByteLength = checked(((width * height) * ((int)GpuPixelFormats.TexelBytes(format: Output.Format))));

            m_consumerPixels = allocatePixels(outputByteLength);
            m_publishedPixels = allocatePixels(outputByteLength);
            m_workingPixels = allocatePixels(outputByteLength);
            m_refreshPeriodTicks = Math.Max(
                val1: 1L,
                val2: ((long)Math.Round(a: (Stopwatch.Frequency / refreshRateHz)))
            );
            m_frameArrivedHandler = OnFrameArrived;
            m_targetClosedHandler = OnTargetClosed;

            m_device = new Win32GraphicsCaptureDevice(
                adapterLuid: adapterLuid,
                format: Output.Format
            );
            m_captureItem = CreateCaptureItem(
                targetHandle: targetHandle,
                targetKind: targetKind
            );
            var initialSize = m_captureItem.Size;

            ValidateSourceExtent(
                height: initialSize.Height,
                width: initialSize.Width
            );
            m_sourceHeight = initialSize.Height;
            m_sourceWidth = initialSize.Width;
            m_device.RecreateReadbacks(
                height: m_sourceHeight,
                width: m_sourceWidth
            );
            m_framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                device: m_device.RuntimeDevice,
                pixelFormat: FramePoolFormatOf(format: Output.Format),
                numberOfBuffers: FramePoolBufferCount,
                size: initialSize
            );
            m_captureSession = m_framePool.CreateCaptureSession(item: m_captureItem);
            m_captureSession.IsCursorCaptureEnabled = false;
            // IsBorderRequired suppresses the Win11 (22000+) yellow capture highlight. The setter can be access-gated,
            // so a failed suppression must not fail capture.
            if (OperatingSystem.IsWindowsVersionAtLeast(
                major: 10,
                minor: 0,
                build: 22000
            )) {
                try {
                    m_captureSession.IsBorderRequired = false;
                } catch {
                }
            }
            m_captureItem.Closed += m_targetClosedHandler;
            m_framePool.FrameArrived += m_frameArrivedHandler;
            m_state = Running;
            m_captureSession.StartCapture();
        } catch {
            m_state = Stopped;
            DetachEvents();
            ReleaseResources();
            throw;
        }
    }

    /// <inheritdoc/>
    public bool TryCapture(out Surface surface) {
        Volatile.Write(
            location: ref m_lastConsumerTicks,
            value: Stopwatch.GetTimestamp()
        );
        if (IsEnded) {
            surface = default;
            return false;
        }

        lock (m_publicationGate) {
            if (
                !m_hasFrame ||
                (m_consumedRevision == m_publishedRevision)
            ) {
                surface = default;
                return false;
            }

            // Triple-buffer ring: the callback only mutates working and PublishWorkingFrame swaps working<->published,
            // so swapping published<->consumer here hands the consumer the latest frame without a full-buffer copy. The
            // returned buffer stays the consumer's until the next TryCapture swaps it back out.
            (m_consumerPixels, m_publishedPixels) = (m_publishedPixels, m_consumerPixels);
            m_consumedRevision = m_publishedRevision;
        }

        surface = Surface.CpuPixels(
            format: Output.Format,
            height: checked((uint)m_targetHeight),
            pixels: m_consumerPixels,
            width: checked((uint)m_targetWidth)
        );
        return true;
    }
    /// <inheritdoc/>
    public void Dispose() {
        lock (m_lifetimeGate) {
            // Another dispose already stopping the feed is waited out in synchronous rounds through the door: its drain
            // is bounded, so a round it outlasts is named rather than abandoned.
            while (m_state == Stopping) {
                if (HostWaits.OnCondition(deadline: WaitDeadline.Synchronous(), monitor: m_lifetimeGate, reason: in StoppingReason) == WaitOutcome.DeadlinePassed) {
                    Abstractions.EngineDiagnostics.For(source: "Puck.Platform.Windows")?.WriteLine(value: $"[capture] a graphics capture feed's dispose has waited {WaitDeadline.SynchronousBudget.TotalSeconds:0} s for another dispose of it to finish; it waits on");
                }
            }

            if (m_state == Stopped) {
                return;
            }

            m_state = Stopping;
            m_isEnded = true;
        }

        DetachEvents();

        // Dispose runs on the render thread. A FrameArrived callback stalled in native D3D11 (driver hang/TDR) must not
        // block teardown forever, so the drain is bounded. On timeout the stalled callback may still touch the native
        // resources and buffers, so they are abandoned (deliberately leaked) rather than freed — a leak on a hung driver
        // beats a use-after-free. Events are already detached and the state is already Stopping.
        var callbacksDrained = true;

        lock (m_lifetimeGate) {
            // Through the door under one synchronous deadline: the dispose cannot resume a drain it gave up on.
            var deadline = WaitDeadline.Synchronous(budget: TimeSpan.FromMilliseconds(value: DisposeTimeoutMilliseconds));

            while (m_activeCallbacks != 0) {
                if (HostWaits.OnCondition(deadline: deadline, monitor: m_lifetimeGate, reason: in CallbacksReason) == WaitOutcome.DeadlinePassed) {
                    callbacksDrained = (m_activeCallbacks == 0);
                    break;
                }
            }
        }

        if (callbacksDrained) {
            ReleaseResources();
        }

        lock (m_lifetimeGate) {
            m_state = Stopped;
            Monitor.PulseAll(obj: m_lifetimeGate);
        }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object _) {
        if (!TryAcquireCallback()) {
            return;
        }

        var ended = false;

        try {
            if (!Monitor.TryEnter(obj: m_callbackGate)) {
                return;
            }

            try {
                PumpFrame(sender: sender);
            } finally {
                Monitor.Exit(obj: m_callbackGate);
            }
        } catch {
            ended = true;
        } finally {
            ReleaseCallback();
        }

        if (ended) {
            EndAndScheduleDispose();
        }
    }
    private void OnTargetClosed(GraphicsCaptureItem _, object __) {
        EndAndScheduleDispose();
    }
    // Never close WGC objects from inside one of their own event invocations. The owner can still dispose immediately
    // after observing IsEnded; this queued cleanup guarantees release when no consumer samples the ended feed.
    [OffPool(reason: OffPoolReason.Io)]
    private void EndAndScheduleDispose() {
        m_isEnded = true;
        if (Interlocked.Exchange(
            location1: ref m_cleanupQueued,
            value: 1
        ) == 0) {
            _ = ThreadPool.UnsafeQueueUserWorkItem(
                callBack: static (Win32GraphicsCaptureFeed feed) => feed.Dispose(),
                state: this,
                preferLocal: false
            );
        }
    }
    private void PumpFrame(Direct3D11CaptureFramePool sender) {
        if (IsEnded) {
            return;
        }
        if (!IsDisplayCurrent()) {
            EndAndScheduleDispose();
            return;
        }

        var resize = false;
        var contentSize = default(SizeInt32);
        var frame = FrameAbi.TryGetNextFrame(pool: ((IWinRTObject)sender).NativeObject.ThisPtr);

        if (frame == 0) {
            return;
        }
        try {
            contentSize = FrameAbi.ContentSize(frame: frame);
            // Minimized/occluded windows may transiently report no drawable content. That is an unavailable frame,
            // not an ended capture item; target closure is reported separately by GraphicsCaptureItem.Closed.
            if (
                (contentSize.Width <= 0) ||
                (contentSize.Height <= 0)
            ) {
                return;
            }

            ValidateSourceExtent(
                height: contentSize.Height,
                width: contentSize.Width
            );
            resize = ((contentSize.Width != m_sourceWidth) || (contentSize.Height != m_sourceHeight));
            if (!resize) {
                ProcessCurrentSizeFrame(frame: frame);
            }
        } finally {
            FrameAbi.CloseAndRelease(frame: frame);
        }

        if (resize) {
            RecreateForSourceSize(size: contentSize);
        }
    }
    private void ProcessCurrentSizeFrame(nint frame) {
        if (m_device!.TryReadCompleted(
            destination: m_workingPixels,
            targetHeight: m_targetHeight,
            targetWidth: m_targetWidth
        )) {
            PublishWorkingFrame();
        }

        var now = Stopwatch.GetTimestamp();

        // A feed nobody has asked a frame of for a second, or for two of its own periods when those are longer, idles: no
        // copy, readback or scale until its consumer asks again, so a screen that is out of view costs the callback thread
        // nothing.
        if (
            (now < m_nextCaptureTicks) ||
            ((now - Volatile.Read(location: ref m_lastConsumerTicks)) > Math.Max(
                val1: ConsumerIdleTicks,
                val2: (2L * m_refreshPeriodTicks)
            ))
        ) {
            return;
        }

        m_nextCaptureTicks += m_refreshPeriodTicks;
        if (
            (m_nextCaptureTicks <= now) ||
            ((now - m_nextCaptureTicks) > m_refreshPeriodTicks)
        ) {
            m_nextCaptureTicks = (now + m_refreshPeriodTicks);
        }

        var texture = FrameAbi.Texture(frame: frame);

        try {
            var runCpuReadback = true;
            var gpuTargets = m_gpuTargets;

            if (gpuTargets is not null) {
                PublishGpuFrame(
                    gpuTargets: gpuTargets,
                    sourceTexture: texture
                );
                // With GPU mode active, throttle the CPU readback to every Nth tick (or off entirely). The
                // divisor keeps the glow and probe fed without paying the full staging-readback cost each frame.
                runCpuReadback = ShouldRunCpuReadback(divisor: gpuTargets.CpuReadbackDivisor);
            }

            if (runCpuReadback) {
                _ = m_device.TryQueueReadback(sourceTexture: texture);
            }
        } finally {
            _ = Marshal.Release(pUnk: texture);
        }
    }
    // Copies the captured frame into a slot no consumer holds and publishes it with the fence value the copy signals. A
    // tick with no free slot is dropped, so a slot a submission still samples is never overwritten. A source/target
    // extent mismatch (a resize between attach and now) pauses GPU publishing — GpuTargetsOutdated reports it — until a
    // matching AttachGpuTargets. Runs under m_callbackGate, so the attached set cannot be swapped mid-copy.
    private void PublishGpuFrame(GpuTargetSet gpuTargets, nint sourceTexture) {
        if (
            (gpuTargets.Width != m_sourceWidth) ||
            (gpuTargets.Height != m_sourceHeight) ||
            !gpuTargets.Slots.TryReserveWriteSlot(slot: out var slot)
        ) {
            return;
        }

        var fenceValue = m_device!.CopyToSharedTarget(
            signal: gpuTargets.Signal,
            sourceTexture: sourceTexture,
            targetTexture: gpuTargets.SlotTextures[slot]
        );

        gpuTargets.Slots.Publish(
            fenceValue: fenceValue,
            slot: slot
        );
        _ = Interlocked.Increment(location: ref m_gpuRevision);
    }
    // Whether the display the target shows on still takes the capture's opening format and encoding (an HDR toggle, or a
    // move to a display that differs in it, ends the feed). It runs on a frame callback or a worker, under m_callbackGate,
    // so the render thread never pays for DXGI, at most once per liveness interval; the probe re-reads the held output's
    // description while its factory is current and only a display change makes it enumerate again.
    private bool IsDisplayCurrent() {
        var now = Environment.TickCount64;

        if ((now - m_lastDisplayCheckTicks) < LivenessCheckIntervalMilliseconds) {
            return true;
        }

        m_lastDisplayCheckTicks = now;
        return m_display.IsCurrent(colorSpace: m_displayProbe.ColorSpaceOf(monitorHandle: MonitorHandle()));
    }
    private void CheckDisplayOnWorker() {
        if (!TryAcquireCallback()) {
            return;
        }

        var ended = false;

        try {
            lock (m_callbackGate) {
                if (!m_isEnded && !IsDisplayCurrent()) {
                    m_isEnded = true;
                    ended = true;
                }
            }
        } catch {
            m_isEnded = true;
            ended = true;
        } finally {
            ReleaseCallback();
        }

        if (ended) {
            EndAndScheduleDispose();
        }
    }
    private bool ShouldRunCpuReadback(int divisor) {
        if (divisor <= 0) {
            return false;
        }

        if (++m_cpuReadbackCounter < divisor) {
            return false;
        }

        m_cpuReadbackCounter = 0;
        return true;
    }
    private void RecreateForSourceSize(SizeInt32 size) {
        ValidateSourceExtent(
            height: size.Height,
            width: size.Width
        );
        m_device!.RecreateReadbacks(
            height: size.Height,
            width: size.Width
        );
        m_framePool!.Recreate(
            device: m_device.RuntimeDevice,
            pixelFormat: FramePoolFormatOf(format: Output.Format),
            numberOfBuffers: FramePoolBufferCount,
            size: size
        );
        m_sourceHeight = size.Height;
        m_sourceWidth = size.Width;
    }
    private void PublishWorkingFrame() {
        lock (m_publicationGate) {
            (m_publishedPixels, m_workingPixels) = (m_workingPixels, m_publishedPixels);
            m_hasFrame = true;
            m_publishedRevision++;
        }
    }
    private bool TryAcquireCallback() {
        lock (m_lifetimeGate) {
            if (m_state != Running) {
                return false;
            }

            m_activeCallbacks++;
            return true;
        }
    }
    private void ReleaseCallback() {
        lock (m_lifetimeGate) {
            m_activeCallbacks--;
            if (m_activeCallbacks == 0) {
                Monitor.PulseAll(obj: m_lifetimeGate);
            }
        }
    }
    private void DetachEvents() {
        if (m_framePool is not null) {
            try {
                m_framePool.FrameArrived -= m_frameArrivedHandler;
            } catch {
            }
        }

        if (m_captureItem is not null) {
            try {
                m_captureItem.Closed -= m_targetClosedHandler;
            } catch {
            }
        }
    }
    private void ReleaseResources() {
        var targetExists = IsTargetAlive();

        if (targetExists) {
            CloseAndRelease(value: m_captureSession);
        } else {
            ReleaseProjection(value: m_captureSession);
        }
        m_captureSession = null;

        if (targetExists) {
            CloseAndRelease(value: m_framePool);
        } else {
            ReleaseProjection(value: m_framePool);
        }
        m_framePool = null;

        if (m_captureItem is IWinRTObject captureItem) {
            try {
                captureItem.NativeObject.Dispose();
            } catch (ObjectDisposedException) {
            }
        }
        m_captureItem = null;

        // Shared targets were opened on the capture device; release them before it. Only reached once callbacks have
        // drained (or from the constructor's failure path), so no copy can still reference a slot texture.
        ReleaseTargetSet(targets: m_gpuTargets);
        m_gpuTargets = null;

        m_device?.Dispose();
        m_device = null;
        // Frame callbacks and display-check workers have drained; queued workers cannot acquire the stopped feed.
        m_displayProbe.Dispose();
    }
    private static void ReleaseTargetSet(GpuTargetSet? targets) {
        if (targets is null) {
            return;
        }

        foreach (var texture in targets.SlotTextures) {
            Win32D3D11.Release(value: texture);
        }

        targets.Signal.Dispose();
    }
    private static void ReleaseProjection(object? value) {
        if (value is IWinRTObject projection) {
            try {
                projection.NativeObject.Dispose();
            } catch (ObjectDisposedException) {
            }
        }
    }
    private static void CloseAndRelease(IDisposable? value) {
        if (value is null) {
            return;
        }

        try {
            value.Dispose();
        } catch {
        } finally {
            ReleaseProjection(value: value);
        }
    }
    private static GraphicsCaptureItem CreateCaptureItem(CaptureTargetKind targetKind, nint targetHandle) {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var itemPointer = ((targetKind == CaptureTargetKind.Monitor)
            ? interop.CreateForMonitor(
                iid: GraphicsCaptureItemGuid,
                monitor: targetHandle
            )
            : interop.CreateForWindow(
                iid: GraphicsCaptureItemGuid,
                window: targetHandle
            )
        );

        try {
            return GraphicsCaptureItem.FromAbi(thisPtr: itemPointer);
        } finally {
            _ = Marshal.Release(pUnk: itemPointer);
        }
    }
    // The Windows Graphics Capture pool format a capture output's frames arrive in.
    private static DirectXPixelFormat FramePoolFormatOf(GpuPixelFormat format) => ((format == GpuPixelFormat.R16G16B16A16Float)
        ? DirectXPixelFormat.R16G16B16A16Float
        : DirectXPixelFormat.B8G8R8A8UIntNormalized);
    private static bool ExceedsResourceBudget(int width, int height) {
        return (
            (width > MaximumDimension) ||
            (height > MaximumDimension) ||
            ((((long)width) * height) > MaximumSourcePixels)
        );
    }
    private static void ValidateOutputExtent(int width, int height) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: height);
        if (ExceedsResourceBudget(
            height: height,
            width: width
        )) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(width),
                message: $"Capture extents are limited to {MaximumDimension} per dimension and {MaximumSourcePixels} pixels."
            );
        }

        _ = checked(((width * height) * 8));
    }
    private static void ValidateSourceExtent(int width, int height) {
        if (
            (width <= 0) ||
            (height <= 0) ||
            ExceedsResourceBudget(
            height: height,
            width: width
        )
        ) {
            throw new InvalidOperationException(message: $"The capture source extent {width}x{height} exceeds the supported resource budget.");
        }
    }

    private enum CaptureTargetKind {
        Window,
        Monitor,
    }
    // The attached GPU targets: the opened shared slot textures, the publication the slots are reserved and published
    // through, the completion signal over the consumer's shared fence, the extent they were sized to and the CPU-readback
    // divisor.
    private sealed class GpuTargetSet(nint[] slotTextures, LatestSlotPublication slots, Win32D3D11CompletionSignal signal, int width, int height, int cpuReadbackDivisor) {
        public int CpuReadbackDivisor { get; } = cpuReadbackDivisor;
        public int Height { get; } = height;
        public Win32D3D11CompletionSignal Signal { get; } = signal;
        public LatestSlotPublication Slots { get; } = slots;
        public nint[] SlotTextures { get; } = slotTextures;
        public int Width { get; } = width;
    }
    [ComImport]
    [ComVisible(true)]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop {
        nint CreateForWindow(nint window, in Guid iid);
        nint CreateForMonitor(nint monitor, in Guid iid);
    }
    // Each frame through its raw ABI. A projection of a frame or its surface is a finalizable runtime wrapper, and one a
    // frame survives a collection to its finalizer, so the feed's frame rate in projections fills the older generation
    // with garbage. Slots after IInspectable's six: IDirect3D11CaptureFramePool TryGetNextFrame 7;
    // IDirect3D11CaptureFrame Surface 6, ContentSize 8; IClosable Close 6. IDirect3DDxgiInterfaceAccess is an IUnknown:
    // GetInterface 3.
    private static unsafe class FrameAbi {
        private static readonly Guid ClosableIid = new("30D5A829-7FA4-4026-83BB-D75BAE4EA99E");
        private static readonly Guid DxgiInterfaceAccessIid = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

        // The pool's next frame with a reference the caller releases, or zero when none is ready.
        public static nint TryGetNextFrame(nint pool) {
            nint frame;

            Marshal.ThrowExceptionForHR(errorCode: ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(
                instance: pool,
                slot: 7
            ))(pool, &frame));

            return frame;
        }
        public static SizeInt32 ContentSize(nint frame) {
            SizeInt32 size;

            Marshal.ThrowExceptionForHR(errorCode: ((delegate* unmanaged[Stdcall]<nint, SizeInt32*, int>)Slot(
                instance: frame,
                slot: 8
            ))(frame, &size));

            return size;
        }
        // The frame's Direct3D 11 texture with a reference the caller releases.
        public static nint Texture(nint frame) {
            nint surface;

            Marshal.ThrowExceptionForHR(errorCode: ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(
                instance: frame,
                slot: 6
            ))(frame, &surface));

            try {
                Marshal.ThrowExceptionForHR(errorCode: Marshal.QueryInterface(
                    iid: in DxgiInterfaceAccessIid,
                    pUnk: surface,
                    ppv: out var access
                ));

                try {
                    var textureIid = ID3D11Texture2D.IID_Guid;
                    nint texture;

                    Marshal.ThrowExceptionForHR(errorCode: ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(
                        instance: access,
                        slot: 3
                    ))(access, &textureIid, &texture));

                    return texture;
                } finally {
                    _ = Marshal.Release(pUnk: access);
                }
            } finally {
                _ = Marshal.Release(pUnk: surface);
            }
        }
        // Closes the frame, returning its buffer to the pool, and releases the caller's reference.
        public static void CloseAndRelease(nint frame) {
            try {
                if (Marshal.QueryInterface(
                    iid: in ClosableIid,
                    pUnk: frame,
                    ppv: out var closable
                ) >= 0) {
                    try {
                        _ = ((delegate* unmanaged[Stdcall]<nint, int>)Slot(
                            instance: closable,
                            slot: 6
                        ))(closable);
                    } finally {
                        _ = Marshal.Release(pUnk: closable);
                    }
                }
            } finally {
                _ = Marshal.Release(pUnk: frame);
            }
        }
        private static void* Slot(nint instance, int slot) => (*(void***)instance)[slot];
    }
}

[SupportedOSPlatform("windows10.0.19041")]
internal sealed unsafe class Win32GraphicsCaptureDevice : IDisposable {
    private const int DxgiErrorWasStillDrawing = unchecked((int)0x887A000A);

    private readonly ReadbackSlot[] m_readbacks = [new(), new(), new()];
    private readonly GpuPixelFormat m_format;

    private ID3D11DeviceContext* m_context;
    private ID3D11Device* m_device;
    private ID3D11Device1* m_device1;
    private ulong[]? m_downscaleAccumulators;
    private int[]? m_downscaleColumns;
    private double[]? m_downscaleSums;
    private IDirect3DDevice? m_runtimeDevice;
    private long m_sequence;
    private int m_sourceHeight;
    private int m_sourceWidth;

    public IDirect3DDevice RuntimeDevice => (m_runtimeDevice ?? throw new ObjectDisposedException(objectName: nameof(Win32GraphicsCaptureDevice)));

    // A LUID pins the device to the render host's adapter so its shared-target opens succeed (cross-adapter shared-handle
    // opens fail); the default (null) keeps the CPU-only path adapter-agnostic. An explicit adapter forces UNKNOWN driver
    // type. device1 carries OpenSharedResource1. The format is the capture output's, B8G8R8A8 or half-float RGBA, which the
    // staging readbacks are created in.
    public Win32GraphicsCaptureDevice(GpuPixelFormat format, long? adapterLuid = null) {
        IDXGIAdapter1* adapter = null;

        m_format = format;

        if (adapterLuid is long luid) {
            adapter = Win32D3D11.FindAdapterByLuid(adapterLuid: luid);
            if (adapter is null) {
                throw new InvalidOperationException(message: $"no DXGI adapter was found with LUID 0x{luid:X16}");
            }
        }

        try {
            Win32D3D11.CreateMultithreadedDevice(
                adapter: ((IDXGIAdapter*)adapter),
                context: out var context,
                device: out var device,
                driverType: ((adapter is null)
                ? D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE
                : D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_UNKNOWN),
                flags: D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT
            );
            m_context = context;
            m_device = device;

            Win32D3D11.ThrowIfFailed(
                hr: ((IUnknown*)device)->QueryInterface<ID3D11Device1>(ppvObject: out var device1),
                operation: "QueryInterface(ID3D11Device1)"
            );
            m_device1 = device1;

            Win32D3D11.ThrowIfFailed(
                hr: ((IUnknown*)device)->QueryInterface<IDXGIDevice>(ppvObject: out var dxgiDevice),
                operation: "QueryInterface(IDXGIDevice)"
            );
            try {
                Win32D3D11.ThrowIfFailed(
                    hr: new HRESULT(value: CreateDirect3D11DeviceFromDXGIDevice(
                        dxgiDevice: ((nint)dxgiDevice),
                        graphicsDevice: out var inspectableDevice
                    )),
                    operation: "CreateDirect3D11DeviceFromDXGIDevice"
                );
                try {
                    m_runtimeDevice = MarshalInterface<IDirect3DDevice>.FromAbi(ptr: inspectableDevice);
                } finally {
                    _ = Marshal.Release(pUnk: inspectableDevice);
                }
            } finally {
                Win32D3D11.Release(value: dxgiDevice);
            }
        } catch {
            Dispose();
            throw;
        } finally {
            Win32D3D11.Release(value: adapter);
        }
    }

    // Opens a consumer-provisioned shared texture (a D3D12 CreateSharedHandle NT handle) on this device; the caller owns
    // the returned ID3D11Texture2D* and releases it via Win32D3D11.Release. Device-level and safe off the callback gate
    // (the device is multithread-protected). Rejects a target whose format or extent CopyResource would silently drop:
    // the capture pool is in the capture's format, B8G8R8A8_UNORM or R16G16B16A16_FLOAT, and a cross-format/extent
    // CopyResource is a release-build no-op, not an error.
    public nint OpenSharedTarget(nint sharedHandle, int expectedWidth, int expectedHeight) {
        using var handle = new SafeFileHandle(
            ownsHandle: false,
            preexistingHandle: sharedHandle
        );

        m_device1->OpenSharedResource1<ID3D11Texture2D>(
            hResource: handle,
            ppResource: out var texture
        );

        D3D11_TEXTURE2D_DESC description;
        var expectedFormat = ((m_format == GpuPixelFormat.R16G16B16A16Float)
            ? DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT
            : DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM);

        texture->GetDesc(pDesc: &description);
        if (
            (description.Format != expectedFormat) ||
            (description.Width != ((uint)expectedWidth)) ||
            (description.Height != ((uint)expectedHeight))
        ) {
            Win32D3D11.Release(value: ((nint)texture));
            throw new ArgumentException(
                message: $"The shared target must be a {expectedWidth}x{expectedHeight} {expectedFormat} texture; got {description.Width}x{description.Height} {description.Format}.",
                paramName: nameof(sharedHandle)
            );
        }

        return ((nint)texture);
    }
    // Opens the consumer's shared fence on this device for a newly attached target set; zero keeps the CPU wait.
    public Win32D3D11CompletionSignal OpenSignal(nint sharedFenceHandle) => new(
        context: ((nint)m_context),
        device: ((nint)m_device),
        sharedFenceHandle: sharedFenceHandle
    );
    // Copies the captured frame into a shared target on the callback thread and completes it through the target set's
    // signal: the fence value the copy signals, or zero once a CPU wait has seen it finish.
    public ulong CopyToSharedTarget(nint targetTexture, nint sourceTexture, Win32D3D11CompletionSignal signal) {
        m_context->CopyResource(
            pDstResource: ((ID3D11Resource*)targetTexture),
            pSrcResource: ((ID3D11Resource*)sourceTexture)
        );

        return signal.Complete();
    }
    public void RecreateReadbacks(int width, int height) {
        ReleaseReadbacks();
        var description = new D3D11_TEXTURE2D_DESC {
            Width = checked((uint)width),
            Height = checked((uint)height),
            MipLevels = 1,
            ArraySize = 1,
            Format = ((m_format == GpuPixelFormat.R16G16B16A16Float)
                ? DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT
                : DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM),
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            Usage = D3D11_USAGE.D3D11_USAGE_STAGING,
            BindFlags = ((D3D11_BIND_FLAG)0),
            CPUAccessFlags = D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ,
            MiscFlags = ((D3D11_RESOURCE_MISC_FLAG)0),
        };

        try {
            foreach (var readback in m_readbacks) {
                ID3D11Texture2D* texture;

                m_device->CreateTexture2D(
                    pDesc: &description,
                    pInitialData: null,
                    ppTexture2D: &texture
                );
                if (texture is null) {
                    throw new InvalidOperationException(message: "D3D11 staging texture creation returned no texture.");
                }

                readback.Texture = texture;
            }
        } catch {
            ReleaseReadbacks();
            throw;
        }

        m_sourceHeight = height;
        m_sourceWidth = width;
    }
    public bool TryQueueReadback(nint sourceTexture) {
        ReadbackSlot? slot = null;

        foreach (var candidate in m_readbacks) {
            if (!candidate.Pending) {
                slot = candidate;
                break;
            }
        }

        if (
            (slot is null) ||
            (slot.Texture is null)
        ) {
            return false;
        }

        m_context->CopyResource(
            pDstResource: ((ID3D11Resource*)slot.Texture),
            pSrcResource: ((ID3D11Resource*)sourceTexture)
        );
        m_context->Flush();
        slot.Pending = true;
        slot.Sequence = ++m_sequence;
        return true;
    }
    public bool TryReadCompleted(byte[] destination, int targetWidth, int targetHeight) {
        var sequenceCeiling = long.MaxValue;

        for (var attempt = 0; (attempt < m_readbacks.Length); attempt++) {
            ReadbackSlot? candidate = null;

            foreach (var readback in m_readbacks) {
                if (
                    readback.Pending &&
                    (readback.Sequence < sequenceCeiling) &&
                    ((candidate is null) || (readback.Sequence > candidate.Sequence))
                ) {
                    candidate = readback;
                }
            }

            if (candidate is null) {
                return false;
            }

            if (TryMap(
                destination: destination,
                readback: candidate,
                targetHeight: targetHeight,
                targetWidth: targetWidth
            )) {
                foreach (var readback in m_readbacks) {
                    if (
                        readback.Pending &&
                        (readback.Sequence <= candidate.Sequence)
                    ) {
                        readback.Pending = false;
                    }
                }

                return true;
            }

            sequenceCeiling = candidate.Sequence;
        }

        return false;
    }

    private bool TryMap(ReadbackSlot readback, byte[] destination, int targetWidth, int targetHeight) {
        var mapped = new D3D11_MAPPED_SUBRESOURCE();
        var vtable = *((nint**)m_context);
        var map = ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, ID3D11Resource*, uint, D3D11_MAP, uint, D3D11_MAPPED_SUBRESOURCE*, HRESULT>)vtable[14]);
        var hr = map(
            m_context,
            ((ID3D11Resource*)readback.Texture),
            0,
            D3D11_MAP.D3D11_MAP_READ,
            ((uint)D3D11_MAP_FLAG.D3D11_MAP_FLAG_DO_NOT_WAIT),
            &mapped
        );

        if (hr.Value == DxgiErrorWasStillDrawing) {
            return false;
        }

        Win32D3D11.ThrowIfFailed(
            hr: hr,
            operation: "ID3D11DeviceContext::Map"
        );
        try {
            if ((m_downscaleColumns is null) || (m_downscaleColumns.Length != targetWidth)) { m_downscaleColumns = new int[targetWidth]; }
            if (m_format == GpuPixelFormat.R16G16B16A16Float) {
                m_downscaleSums ??= new double[(targetWidth * 4)];
                ScaleMappedHalf(
                    columns: m_downscaleColumns,
                    destination: destination,
                    source: ((byte*)mapped.pData),
                    sourceHeight: m_sourceHeight,
                    sourceRowPitch: mapped.RowPitch,
                    sourceWidth: m_sourceWidth,
                    sums: m_downscaleSums,
                    targetHeight: targetHeight,
                    targetWidth: targetWidth
                );
            } else {
                m_downscaleAccumulators ??= new ulong[(targetWidth * 4)];
                ScaleMapped(
                    accumulators: m_downscaleAccumulators,
                    columns: m_downscaleColumns,
                    destination: destination,
                    source: ((byte*)mapped.pData),
                    sourceHeight: m_sourceHeight,
                    sourceRowPitch: mapped.RowPitch,
                    sourceWidth: m_sourceWidth,
                    targetHeight: targetHeight,
                    targetWidth: targetWidth
                );
            }
        } finally {
            m_context->Unmap(
                pResource: ((ID3D11Resource*)readback.Texture),
                Subresource: 0
            );
        }

        return true;
    }
    // Each target column's end in source columns, exclusive, for a box downscale: floor division puts source column sx in
    // target column (sx * targetWidth) / sourceWidth, so column x holds the source columns below
    // ceil((x + 1) * sourceWidth / targetWidth). A row then walks each bucket's run with no division per pixel.
    private static void ColumnEnds(Span<int> ends, int sourceWidth, int targetWidth) {
        for (var x = 0; (x < ends.Length); x++) {
            ends[x] = ((int)(((long)(x + 1)) * sourceWidth).CeilingDivide(divisor: targetWidth));
        }
    }
    private static void ScaleMapped(byte* source, uint sourceRowPitch, int sourceWidth, int sourceHeight, byte[] destination, int targetWidth, int targetHeight, ulong[] accumulators, int[] columns) {
        var target = MemoryMarshal.Cast<byte, uint>(span: destination.AsSpan());

        if (
            (sourceWidth == targetWidth) &&
            (sourceHeight == targetHeight)
        ) {
            for (var y = 0; (y < targetHeight); y++) {
                var sourceRow = (source + (((long)y) * sourceRowPitch));
                var targetRow = (y * targetWidth);

                for (var x = 0; (x < targetWidth); x++) {
                    target[(targetRow + x)] = Unsafe.ReadUnaligned<uint>(source: (sourceRow + (((long)x) * 4))) | 0xFF000000u;
                }
            }

            return;
        }

        if (
            (sourceWidth < targetWidth) ||
            (sourceHeight < targetHeight)
        ) {
            for (var y = 0; (y < targetHeight); y++) {
                var sourceY = ((((long)y) * sourceHeight) / targetHeight);
                var sourceRow = (source + (sourceY * sourceRowPitch));
                var targetRow = (y * targetWidth);

                for (var x = 0; (x < targetWidth); x++) {
                    var sourceX = ((((long)x) * sourceWidth) / targetWidth);

                    target[(targetRow + x)] = Unsafe.ReadUnaligned<uint>(source: (sourceRow + (sourceX * 4))) | 0xFF000000u;
                }
            }

            return;
        }

        // Downscale: box-filter area average. Floor division partitions the source rows into target row bands and the
        // source columns into target column buckets, so a single row-major pass over the source accumulates each pixel
        // into exactly one target bucket. Every bucket receives at least one source pixel because neither dimension is
        // upscaled, so the divisor is always non-zero. Accumulators are 64-bit: one bucket can absorb the entire source
        // extent budget (MaximumSourcePixels * 255 overflows a 32-bit sum).
        var accumulatorSpan = accumulators.AsSpan();
        var ends = columns.AsSpan(start: 0, length: targetWidth);

        ColumnEnds(ends: ends, sourceWidth: sourceWidth, targetWidth: targetWidth);
        for (var y = 0; (y < targetHeight); y++) {
            accumulatorSpan.Clear();
            var sourceY0 = ((((long)y) * sourceHeight) / targetHeight);
            var sourceY1 = ((((long)(y + 1)) * sourceHeight) / targetHeight);

            for (var sy = sourceY0; (sy < sourceY1); sy++) {
                var sourceRow = (source + (sy * sourceRowPitch));
                var sx = 0;

                for (var column = 0; (column < targetWidth); column++) {
                    var bucket = (column * 4);
                    var (b, g, r) = (0UL, 0UL, 0UL);
                    var end = ends[column];
                    var start = sx;

                    for (; (sx < end); sx++) {
                        var pixel = Unsafe.ReadUnaligned<uint>(source: (sourceRow + (((long)sx) * 4)));

                        b += pixel & 0xFFu;
                        g += (pixel >> 8) & 0xFFu;
                        r += (pixel >> 16) & 0xFFu;
                    }
                    accumulatorSpan[bucket] += b;
                    accumulatorSpan[(bucket + 1)] += g;
                    accumulatorSpan[(bucket + 2)] += r;
                    accumulatorSpan[(bucket + 3)] += (ulong)(end - start);
                }
            }

            var targetRow = (y * targetWidth);

            for (var x = 0; (x < targetWidth); x++) {
                var bucket = (x * 4);
                var count = accumulatorSpan[(bucket + 3)];
                var b = ((uint)(accumulatorSpan[bucket] / count));
                var g = ((uint)(accumulatorSpan[(bucket + 1)] / count));
                var r = ((uint)(accumulatorSpan[(bucket + 2)] / count));

                target[(targetRow + x)] = b | (g << 8) | (r << 16) | 0xFF000000u;
            }
        }
    }
    // ScaleMapped for half-float RGBA scRGB: the same nearest-pixel upscale and box-filter downscale, which at an equal
    // extent copies each pixel, alpha forced opaque, the box averaging linear light in double precision so an HDR
    // highlight keeps its luminance.
    private static void ScaleMappedHalf(byte* source, uint sourceRowPitch, int sourceWidth, int sourceHeight, byte[] destination, int targetWidth, int targetHeight, double[] sums, int[] columns) {
        const ulong ColorMask = 0x0000_FFFF_FFFF_FFFFUL;
        // Half.One in the alpha channel's 16 bits.
        const ulong OpaqueAlpha = (0x3C00UL << 48);

        var target = MemoryMarshal.Cast<byte, ulong>(span: destination.AsSpan());

        if (
            (sourceWidth < targetWidth) ||
            (sourceHeight < targetHeight)
        ) {
            for (var y = 0; (y < targetHeight); y++) {
                var sourceY = ((((long)y) * sourceHeight) / targetHeight);
                var sourceRow = (source + (sourceY * sourceRowPitch));
                var targetRow = (y * targetWidth);

                for (var x = 0; (x < targetWidth); x++) {
                    var sourceX = ((((long)x) * sourceWidth) / targetWidth);

                    target[(targetRow + x)] = (Unsafe.ReadUnaligned<ulong>(source: (sourceRow + (sourceX * 8))) & ColorMask) | OpaqueAlpha;
                }
            }

            return;
        }

        var sumSpan = sums.AsSpan();
        var ends = columns.AsSpan(start: 0, length: targetWidth);

        ColumnEnds(ends: ends, sourceWidth: sourceWidth, targetWidth: targetWidth);
        for (var y = 0; (y < targetHeight); y++) {
            sumSpan.Clear();
            var sourceY0 = ((((long)y) * sourceHeight) / targetHeight);
            var sourceY1 = ((((long)(y + 1)) * sourceHeight) / targetHeight);

            for (var sy = sourceY0; (sy < sourceY1); sy++) {
                var sourceRow = (source + (sy * sourceRowPitch));
                var sx = 0;

                // Each bucket's sums take its pixels one at a time in source order, as the light's rounding expects.
                for (var column = 0; (column < targetWidth); column++) {
                    var bucket = (column * 4);
                    var end = ends[column];

                    for (; (sx < end); sx++) {
                        var pixel = (sourceRow + (((long)sx) * 8));

                        sumSpan[bucket] += ((double)Unsafe.ReadUnaligned<Half>(source: pixel));
                        sumSpan[(bucket + 1)] += ((double)Unsafe.ReadUnaligned<Half>(source: (pixel + 2)));
                        sumSpan[(bucket + 2)] += ((double)Unsafe.ReadUnaligned<Half>(source: (pixel + 4)));
                        sumSpan[(bucket + 3)]++;
                    }
                }
            }

            var targetRow = (y * targetWidth);

            for (var x = 0; (x < targetWidth); x++) {
                var bucket = (x * 4);
                var count = sumSpan[(bucket + 3)];

                target[(targetRow + x)] = BitConverter.HalfToUInt16Bits(value: ((Half)(sumSpan[bucket] / count)))
                    | (((ulong)BitConverter.HalfToUInt16Bits(value: ((Half)(sumSpan[(bucket + 1)] / count)))) << 16)
                    | (((ulong)BitConverter.HalfToUInt16Bits(value: ((Half)(sumSpan[(bucket + 2)] / count)))) << 32)
                    | OpaqueAlpha;
            }
        }
    }

    public void Dispose() {
        ReleaseReadbacks();
        if (m_runtimeDevice is not null) {
            try {
                m_runtimeDevice.Dispose();
            } finally {
                ((IWinRTObject)m_runtimeDevice).NativeObject.Dispose();
            }
            m_runtimeDevice = null;
        }


        Win32D3D11.Release(value: m_device1);
        m_device1 = null;
        Win32D3D11.Release(value: m_context);
        m_context = null;
        Win32D3D11.Release(value: m_device);
        m_device = null;
    }

    private void ReleaseReadbacks() {
        foreach (var readback in m_readbacks) {
            Win32D3D11.Release(value: readback.Texture);
            readback.Texture = null;

            readback.Pending = false;
            readback.Sequence = 0;
        }

        m_sourceHeight = 0;
        m_sourceWidth = 0;
    }
    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

    private sealed class ReadbackSlot {
        public bool Pending { get; set; }
        public long Sequence { get; set; }
        public ID3D11Texture2D* Texture { get; set; }
    }
}
