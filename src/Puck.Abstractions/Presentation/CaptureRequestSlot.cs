
namespace Puck.Abstractions.Presentation;

/// <summary>
/// The single-request arm, serve, forward and refuse state an <see cref="ICaptureRequestTarget"/> keeps for the
/// capture it owes its next produced frame.
/// </summary>
/// <remarks>Arming and serving are the render host's pump, so this carries no synchronization of its own. A node
/// holding a slot still owns the two facts the slot cannot see: whether it has been disposed, and whether a
/// capture-capable node deeper in its chain is already armed. A request its requester refused while it was armed
/// (<see cref="FrameCaptureRequest.TryFail"/>) is withdrawn: the slot no longer reports it as pending, and drops it
/// instead of serving or forwarding it.</remarks>
public sealed class CaptureRequestSlot {
    /// <summary>The reason a capture armed when the graphics device was lost is refused with
    /// (<see cref="RefuseForDeviceLoss"/>), carried by the <see cref="Gpu.DeviceLostException"/> its request
    /// completes with.</summary>
    public const string DeviceLostReason = "the graphics device was lost before a frame served the capture";

    private FrameCaptureRequest? m_request;

    /// <summary>Gets the request currently being written inside <see cref="Serve"/>, or <see langword="null"/> outside
    /// it, so a cached writer can read its <see cref="FrameCaptureRequest.MeasurementStamp"/>.</summary>
    public FrameCaptureRequest? Serving { get; private set; }

    /// <summary>Gets the path armed on this slot, or <see langword="null"/>. A busy diagnostic, not a success
    /// signal: the completed write is observed through the request's own
    /// <see cref="FrameCaptureRequest.Completion"/>. A withdrawn request is not pending.</summary>
    public string? PendingPath => ((m_request is { Completion.IsCompleted: false } request)
        ? request.Path
        : null
    );

    /// <summary>Arms a request on this slot.</summary>
    /// <param name="request">The unserved request.</param>
    /// <param name="pendingPath">The owning node's whole-chain <see cref="ICaptureRequestTarget.PendingCapturePath"/>,
    /// which must be <see langword="null"/> for the arm to be accepted.</param>
    /// <exception cref="InvalidOperationException">A capture is already pending, the request is terminal, or the request
    /// is presented (<see cref="FrameCaptureMode.Presented"/>), which only the render-graph runtime serves.</exception>
    public void Arm(FrameCaptureRequest request, string? pendingPath) {
        ArgumentNullException.ThrowIfNull(argument: request);

        if (request.Mode != FrameCaptureMode.Settled) {
            throw new InvalidOperationException(message: "A presented capture is served by the render-graph runtime; arm it on the runtime or its root.");
        }
        if (
            (pendingPath is not null) ||
            request.Completion.IsCompleted
        ) {
            throw new InvalidOperationException(message: "A capture is already pending or the request is terminal.");
        }

        m_request = request;
    }
    /// <summary>Hands an armed request to a capture-capable inner node, so the readback lands on whatever actually
    /// produced the shown frame. A request stays armed here when the inner cannot serve it, which is what stops it
    /// from vanishing silently.</summary>
    /// <param name="target">The inner node, or <see langword="null"/> when it captures nothing.</param>
    public void Forward(ICaptureRequestTarget? target) {
        DropWithdrawn();

        if (
            (m_request is not { } request) ||
            (target is null)
        ) {
            return;
        }

        target.RequestCapture(request: request);

        m_request = null;
    }
    /// <summary>Fails an unserved request and clears the slot — the disposal path, where no frame will ever serve it.</summary>
    /// <param name="error">The reason no capture will be written.</param>
    public void Refuse(Exception error) {
        ArgumentNullException.ThrowIfNull(argument: error);

        _ = m_request?.TryFail(error: error);
        m_request = null;
    }
    /// <summary>Fails an unserved request with a <see cref="Gpu.DeviceLostException"/> carrying
    /// <see cref="DeviceLostReason"/> and clears the slot — the device-loss path (<c>IRenderRoot.OnDeviceLost</c>),
    /// where the frame the request was armed for will not be produced on the lost device.</summary>
    public void RefuseForDeviceLoss() =>
        Refuse(error: new Gpu.DeviceLostException(message: DeviceLostReason));
    /// <summary>Serves the armed request, if any, and clears the slot before the write so a failing write cannot
    /// leave the slot busy. A failed write is reported to standard error; the request itself carries the outcome.</summary>
    /// <param name="failureLabel">The stderr prefix a failed write is reported under.</param>
    /// <param name="writer">The readback and PNG writer, which must close the file before returning.</param>
    /// <param name="tick">The tick of the state the image the writer reads was rendered from
    /// (<see cref="FrameCaptureRequest.Write"/>); <see langword="null"/> when the serving node names none.</param>
    /// <param name="frame">The serving node's ordinal of the frame that rendered that image; <see langword="null"/> when
    /// the serving node counts none.</param>
    /// <param name="label">The label of the frame that rendered that image (<see cref="FrameCaptureResult.Label"/>);
    /// unclassified when the serving node names none.</param>
    /// <exception cref="Gpu.DeviceLostException">The readback lost the graphics device; the request already carries
    /// the same failure.</exception>
    public void Serve(string failureLabel, Action<string> writer, ulong? tick = null, ulong? frame = null, DeliveryLabel label = default) {
        ArgumentException.ThrowIfNullOrEmpty(argument: failureLabel);
        ArgumentNullException.ThrowIfNull(argument: writer);

        DropWithdrawn();

        if (m_request is not { } request) {
            return;
        }

        m_request = null;
        Serving = request;
        try {
            if (request.Write(
                frame: frame,
                label: label,
                tick: tick,
                writer: writer
            ).Error is { } error) {
                EngineDiagnostics.For(source: "Puck.Abstractions")?.WriteLine(value: $"{failureLabel} -> {request.Path} ({error.Message})");
            }
        } finally {
            Serving = null;
        }
    }

    // A request its requester refused while it was armed is dropped before anything could serve or forward it.
    private void DropWithdrawn() {
        if (m_request is { Completion.IsCompleted: true }) {
            m_request = null;
        }
    }
}
