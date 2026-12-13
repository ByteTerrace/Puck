using System.Globalization;
using Microsoft.Extensions.Logging;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Waiting;
using Puck.Abstractions.Windowing;
using Puck.Hosting;

namespace Puck.Launcher;

/// <summary>Rebuilds a lost graphics device, and whatever the host holds on it, in place. The windowed host rebuilds
/// through its presenter and the window's surface binding; the offscreen host through the rebuild its GPU activation
/// registers, which holds the hidden window's surface binding on Vulkan and recreates the Direct3D 12 device with no
/// swap chain.</summary>
public interface IDeviceRebuild {
    /// <summary>Destroys the lost device and creates its replacement in place, so every holder of the published device
    /// context keeps a valid reference. Called on the pump thread, after the render root has released its device
    /// resources.</summary>
    /// <exception cref="DeviceLostException">No device could be created yet; the recovery owes the rebuild and calls again
    /// from a later iteration's poll (<see cref="DeviceLossRecovery.Poll"/>).</exception>
    void Rebuild();
}
/// <summary>The windowed host's <see cref="IDeviceRebuild"/>: its presenter recreates the device and its presentation
/// resources on the window's surface.</summary>
/// <param name="Presenter">The presenter that rebuilds the device.</param>
/// <param name="Binding">The window's surface binding the swap chain is re-bound to.</param>
/// <param name="Width">The surface width, in pixels.</param>
/// <param name="Height">The surface height, in pixels.</param>
public sealed record PresenterDeviceRebuild(IDeviceLostRecoverable Presenter, NativeSurfaceBinding Binding, uint Width, uint Height) : IDeviceRebuild {
    /// <inheritdoc/>
    public void Rebuild() =>
        Presenter.RecoverFromDeviceLoss(
            binding: Binding,
            height: Height,
            width: Width
        );
}
/// <summary>Where a device loss's recovery stands after a step of it (<see cref="DeviceLossRecovery.Begin"/>,
/// <see cref="DeviceLossRecovery.Poll"/>).</summary>
public enum DeviceRecoveryStep {
    /// <summary>The device is rebuilt: the host renders on it from its next iteration.</summary>
    Rebuilt,
    /// <summary>The adapter is still absent: the host renders nothing this iteration, and polls the recovery again after
    /// its next control phase.</summary>
    Pending,
    /// <summary>The run ends: there is nothing to rebuild through, too many losses came in a row, the lost device was kept
    /// with work it never finished, or no device returned within <see cref="DeviceLossRecovery.ReacquireBudget"/>.</summary>
    GaveUp,
}
/// <summary>
/// The one device-loss policy both GPU hosts follow, on the pump thread, when a frame surfaces a
/// <see cref="DeviceLostException"/>. The loss (<see cref="Begin"/>) writes a <see cref="LossLinePrefix"/> console line
/// naming the reason, drains what it can, has the render root release its device resources
/// (<see cref="IRenderRoot.OnDeviceLost"/>, which also fails every capture armed at the loss with
/// <c>CaptureRequestSlot.DeviceLostReason</c>), drains the device's retirement (<see cref="GpuDeviceRetirement.Drain"/>),
/// and then tries the rebuild through an <see cref="IDeviceRebuild"/> at once. While the adapter is absent the rebuild is
/// owed (<see cref="Pending"/>): the host polls it once an iteration, after its control phase (<see cref="Poll"/>), and
/// renders nothing meanwhile, so the console and the control phase keep running while the adapter returns. A poll backs
/// off through the wait door towards the next attempt, which comes <see cref="ReacquireBackoff"/> after the last; on the
/// pump that backoff is a slice the iteration's allowance clips, so no poll holds the pump past one allowance. The
/// fixed-step simulation is never touched.
/// <para>A host gives up when there is nothing to rebuild through, when no device returns within
/// <see cref="ReacquireBudget"/> of the loss, or when <see cref="MaxConsecutiveRecoveries"/> losses follow one another
/// with fewer than <see cref="StableFrames"/> frames produced after each rebuild: a loss the rebuilt device meets again
/// within a few frames (an invalid call the next frame repeats) continues the streak rather than counting as recovered.
/// It has drained and released the render root, refusing every armed capture, before it gives up, the same as when it
/// recovers.</para>
/// </summary>
public sealed class DeviceLossRecovery {
    /// <summary>The prefix of the console line written to standard error for each loss: <c>[device-lost] reason
    /// 0x…; recovering (attempt n/max)</c>, the reason being the low 32 bits of
    /// <see cref="DeviceLostException.ReasonCode"/> (a Direct3D 12 removal reason, or a Vulkan result); a loss within a
    /// streak adds the frames the previous rebuild produced, and every line ends with what surfaced the loss (the first
    /// line of the exception's message).</summary>
    public const string LossLinePrefix = "[device-lost]";
    /// <summary>The most losses in one streak recovered from before the run gives up, so a permanently dead device, or
    /// one every rebuild loses again, fails the run rather than spinning.</summary>
    public const int MaxConsecutiveRecoveries = 8;
    /// <summary>The frames a rebuilt device produces before its recovery counts as done and the streak ends; a loss
    /// before then continues the streak.</summary>
    public const int StableFrames = 120;

    /// <summary>The time between rebuild attempts while the adapter is absent; a poll backs off towards the next attempt
    /// through the wait door (<see cref="HostWaits.Backoff"/>). A default awaiting measurement of how soon a removed
    /// adapter returns.</summary>
    public static readonly TimeSpan ReacquireBackoff = TimeSpan.FromMilliseconds(value: 250);
    /// <summary>How long one loss's recovery waits for the device to return. A full adapter removal can leave the
    /// driver unable to reinitialize in this process at all, so the wait is bounded. Measured: a loss recovers in one
    /// attempt in 2.3–2.4 s on the Steam Machine (Vulkan) and in 4.2–8.7 s on an RTX 2060 (D3D12, a removal 7.9 s), so the
    /// budget is over three times the slowest; the host renders nothing for it while the adapter is absent, though its
    /// console and control phase run on.</summary>
    public static readonly TimeSpan ReacquireBudget = TimeSpan.FromSeconds(value: 30);

    private static readonly WaitReason ReacquireReason = new(Subsystem: "gpu", WaitsFor: "a lost device's adapter to return");

    private readonly ILogger m_logger;
    private readonly IRenderRoot m_root;
    private readonly IHostContext m_rootHostContext;
    private readonly Action<TimeSpan> m_backoff;
    private readonly TimeProvider m_time;
    private readonly Action<string> m_writeLine;

    private int m_streak;
    // The frames produced since the last rebuild, while a streak is open.
    private int m_framesSinceRebuild;
    // The rebuild a loss still owes while the adapter is absent, and, on m_time, when the loss's budget ends and when the
    // next attempt is due; whether an attempt has already found the adapter absent.
    private IDeviceRebuild? m_owed;
    private long m_budgetEnds;
    private long m_nextAttempt;
    private bool m_absent;

    /// <summary>Initializes a new instance of the <see cref="DeviceLossRecovery"/> class for one host run.</summary>
    /// <param name="logger">The host's logger, which records the reason's detail and the recovery's outcome.</param>
    /// <param name="root">The render root, which releases its device resources.</param>
    /// <param name="rootHostContext">The root host context whose published device context is drained.</param>
    /// <param name="writeLine">Writes one console line; the host passes its console output.</param>
    /// <param name="time">The clock the reacquire budget and backoff are measured on; the system clock when
    /// <see langword="null"/>.</param>
    /// <param name="backoff">Backs a poll off for at most the time it is handed, before the next attempt; when
    /// <see langword="null"/>, a backoff through the wait door under a slice deadline (<see cref="HostWaits.Backoff"/>),
    /// which on the pump the iteration's allowance clips.</param>
    /// <exception cref="ArgumentNullException"><paramref name="logger"/>, <paramref name="root"/>,
    /// <paramref name="rootHostContext"/> or <paramref name="writeLine"/> is <see langword="null"/>.</exception>
    public DeviceLossRecovery(ILogger logger, IRenderRoot root, IHostContext rootHostContext, Action<string> writeLine, TimeProvider? time = null, Action<TimeSpan>? backoff = null) {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(rootHostContext);
        ArgumentNullException.ThrowIfNull(writeLine);

        m_logger = logger;
        m_root = root;
        m_rootHostContext = rootHostContext;
        m_backoff = (backoff ?? (static left => HostWaits.Backoff(deadline: WaitDeadline.In(budget: left), reason: in ReacquireReason)));
        m_time = (time ?? TimeProvider.System);
        m_writeLine = writeLine;
    }

    /// <summary>Gets the number of losses recovered from, or being recovered from, in the current streak: since the
    /// device last produced <see cref="StableFrames"/> frames after a rebuild.</summary>
    public int Streak => m_streak;
    /// <summary>Gets whether a loss's rebuild is still owed: the adapter was absent at the last attempt, and the host
    /// polls the recovery (<see cref="Poll"/>) after each control phase instead of rendering.</summary>
    public bool Pending => (m_owed is not null);

    /// <summary>Counts one frame a GPU host is about to produce against the operator's armed loss
    /// (<c>gpu.faults lose|remove</c>, <see cref="GpuCreationFaults.ThrowIfLossDue{TState}"/>): on its frame a loss
    /// throws, and a removal removes the device the host context publishes, when it is an
    /// <see cref="IGpuDeviceRemoval"/>, so the frame's own GPU calls fail as a real removal's do. A host calls it once per
    /// frame, inside the frame body this policy guards.</summary>
    /// <param name="faults">The host's creation faults, or <see langword="null"/> when it has none.</param>
    /// <param name="rootHostContext">The root host context whose published device context a removal removes.</param>
    /// <exception cref="DeviceLostException">This is the frame the armed loss fires on, and the loss is synthetic or the
    /// device could not be removed.</exception>
    public static void CountFrame(GpuCreationFaults? faults, IHostContext rootHostContext) =>
        faults?.ThrowIfLossDue(
            removal: static host => (host.TryResolveCapability<IGpuDeviceContext>(capability: out var deviceContext)
                ? (deviceContext as IGpuDeviceRemoval)
                : null),
            state: rootHostContext
        );

    /// <summary>Records a frame produced on the device; the <see cref="StableFrames"/>th since the last rebuild ends the
    /// current streak of losses.</summary>
    public void NoteFrameProduced() {
        if ((0 == m_streak) || (++m_framesSinceRebuild < StableFrames)) {
            return;
        }

        m_logger.LogInformation(
            message: "Graphics device recovered; rendering resumed after {Attempts} attempt(s).",
            m_streak
        );
        m_streak = 0;
        m_framesSinceRebuild = 0;
    }
    /// <summary>Begins the recovery from one device loss (see the class summary for the order), trying the rebuild once
    /// before it returns.</summary>
    /// <param name="deviceLost">The loss the frame surfaced.</param>
    /// <param name="rebuild">The host's way to rebuild the device, or <see langword="null"/> when it has none.</param>
    /// <returns><see cref="DeviceRecoveryStep.Rebuilt"/> when the device was rebuilt and the host renders on from its
    /// next iteration; <see cref="DeviceRecoveryStep.Pending"/> when the adapter is absent and the host polls
    /// (<see cref="Poll"/>); <see cref="DeviceRecoveryStep.GaveUp"/> when the host must end the run.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="deviceLost"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A rebuild is still owed for an earlier loss: a host renders nothing
    /// while one is, so no frame can surface another.</exception>
    public DeviceRecoveryStep Begin(DeviceLostException deviceLost, IDeviceRebuild? rebuild) {
        ArgumentNullException.ThrowIfNull(deviceLost);

        if (Pending) {
            throw new InvalidOperationException(message: "A device loss began while the rebuild of an earlier one is still owed; the host renders nothing until it is polled to an end.");
        }

        var since = ((m_streak > 0) ? string.Create(provider: CultureInfo.InvariantCulture, handler: $", {m_framesSinceRebuild} frame(s) after the previous rebuild") : string.Empty);
        var surfaced = deviceLost.Message.AsSpan();
        var lineEnd = surfaced.IndexOfAny(value0: '\r', value1: '\n');

        ++m_streak;
        m_framesSinceRebuild = 0;
        m_writeLine(string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"{LossLinePrefix} reason 0x{unchecked((uint)deviceLost.ReasonCode):X8}; recovering (attempt {m_streak}/{MaxConsecutiveRecoveries}{since}): {((lineEnd < 0) ? surfaced : surfaced[..lineEnd])}"
        ));

        var givesUp = ((rebuild is null) || (m_streak > MaxConsecutiveRecoveries));

        if (rebuild is null) {
            m_logger.LogError(
                exception: deviceLost,
                message: "Graphics device lost (reason 0x{Reason:X}), and this host has no way to rebuild it.",
                deviceLost.ReasonCode
            );
        } else if (givesUp) {
            m_logger.LogError(
                exception: deviceLost,
                message: "Graphics device lost {Count} times in a row, each rebuilt device lost again within {Frames} frames (reason 0x{Reason:X}); ending the run.",
                MaxConsecutiveRecoveries,
                StableFrames,
                deviceLost.ReasonCode
            );
        } else {
            m_logger.LogWarning(
                exception: deviceLost,
                message: "Graphics device lost (reason 0x{Reason:X}); recovering.",
                deviceLost.ReasonCode
            );
        }

        // A still-working device (a reset, or the synthetic loss) must finish its work before anything on it is
        // destroyed; a removed one has nothing left to finish. The drain is a teardown's (GpuTeardown): a device neither
        // finished nor proven lost by its deadline is kept, with everything on it, until the process exits, so nothing is
        // released under its queued work and the run ends rather than rebuild over it.
        var deviceContext = (m_rootHostContext.TryResolveCapability<IGpuDeviceContext>(capability: out var resolved) ? resolved : null);

        if (GpuTeardown.Drain(device: deviceContext) == GpuTeardownOutcome.Kept) {
            GpuTeardown.Keep(closure: m_root, owner: "the render root of a device lost mid-work");
            m_logger.LogError(
                message: "The lost graphics device neither finished its work nor reported its removal within {Seconds}s; its resources are kept and the run ends.",
                GpuTeardown.Deadline.TotalSeconds
            );

            return DeviceRecoveryStep.GaveUp;
        }

        // Every object on the device is released before the device goes, and every capture armed at the loss is refused,
        // whether or not the run goes on: a run that gives up must not leave a capture to end as unserved or to meet a
        // disposed root. The rebuild below replaces the device in place. What owners retired to the device (a released
        // residency's tables), the root's loss included, waits for no checkpoint of the lost device; a root whose
        // retired objects hand builds on to an owner of its own drains the retirement itself first.
        m_root.OnDeviceLost();
        deviceContext?.Services.Retirement.Drain();

        if ((rebuild is null) || givesUp) {
            return DeviceRecoveryStep.GaveUp;
        }

        var now = m_time.GetTimestamp();

        m_owed = rebuild;
        m_budgetEnds = (now + TicksOf(span: ReacquireBudget));
        m_nextAttempt = now;
        m_absent = false;

        return Attempt();
    }
    /// <summary>Takes the next step of a loss whose rebuild is owed (<see cref="Pending"/>): the host calls it once an
    /// iteration, after its control phase, and renders nothing while it answers <see cref="DeviceRecoveryStep.Pending"/>.
    /// Before the next attempt is due it backs off towards it through the wait door, for at most what the iteration's
    /// allowance leaves on the pump; once it is due it tries the rebuild.</summary>
    /// <returns><see cref="DeviceRecoveryStep.Rebuilt"/> when the device was rebuilt (or no rebuild was owed);
    /// <see cref="DeviceRecoveryStep.Pending"/> while the adapter is absent within the budget;
    /// <see cref="DeviceRecoveryStep.GaveUp"/> when the budget passed with no device, and the host must end the run.</returns>
    public DeviceRecoveryStep Poll() {
        if (!Pending) {
            return DeviceRecoveryStep.Rebuilt;
        }

        var left = (m_nextAttempt - m_time.GetTimestamp());

        if (left > 0L) {
            m_backoff(TimeSpan.FromSeconds(value: (left / ((double)m_time.TimestampFrequency))));
            if (m_time.GetTimestamp() < m_nextAttempt) {
                return DeviceRecoveryStep.Pending;
            }
        }

        return Attempt();
    }

    // One rebuild attempt of the loss that owes it: the device returns, the adapter is still absent within the budget, or
    // the budget has passed.
    private DeviceRecoveryStep Attempt() {
        var rebuild = m_owed!;

        try {
            rebuild.Rebuild();
        } catch (DeviceLostException absent) {
            var now = m_time.GetTimestamp();

            if (now >= m_budgetEnds) {
                m_owed = null;
                m_logger.LogError(
                    exception: absent,
                    message: "The graphics device did not return within {Seconds}s of the loss (reason 0x{Reason:X}); it cannot be reinitialized in this process.",
                    ReacquireBudget.TotalSeconds,
                    absent.ReasonCode
                );

                return DeviceRecoveryStep.GaveUp;
            }
            if (!m_absent) {
                m_logger.LogWarning(
                    message: "The graphics device is still absent; trying again every {Backoff}ms for up to {Seconds}s while the host runs on without rendering.",
                    ReacquireBackoff.TotalMilliseconds,
                    ReacquireBudget.TotalSeconds
                );
                m_absent = true;
            }
            m_nextAttempt = (now + TicksOf(span: ReacquireBackoff));

            return DeviceRecoveryStep.Pending;
        }

        m_owed = null;
        if (m_absent) {
            m_logger.LogInformation(message: "A graphics device returned; its resources are rebuilt.");
        }

        return DeviceRecoveryStep.Rebuilt;
    }
    private long TicksOf(TimeSpan span) => ((long)(span.TotalSeconds * m_time.TimestampFrequency));
}
