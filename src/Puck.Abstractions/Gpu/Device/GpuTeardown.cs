using Puck.Abstractions.Waiting;

namespace Puck.Abstractions.Gpu;

/// <summary>How a teardown's drain of a device ended (<see cref="GpuTeardown"/>): the three outcomes a release
/// follows.</summary>
public enum GpuTeardownOutcome : byte {
    /// <summary>The device finished every piece of work queued on it: what that work read may be released.</summary>
    Drained = 0,
    /// <summary>The device was proven lost (Direct3D 12 reported its removal, Vulkan answered
    /// <c>VK_ERROR_DEVICE_LOST</c>): it runs nothing further, so what its work read may be released.</summary>
    DeviceLost = 1,
    /// <summary>The device neither finished its work nor was proven lost by the teardown's deadline: that work may still
    /// read what the teardown would release, so the closure stays unreleased, kept until the process exits
    /// (<see cref="GpuTeardown.Keep"/>).</summary>
    Kept = 2,
}

/// <summary>
/// The one drain a teardown takes before it releases what a device's queued work may read, and the three outcomes a
/// release follows (<see cref="GpuTeardownOutcome"/>). A fence wait otherwise waits however long a slow device takes
/// (<see cref="GpuFenceWait"/>), since only the operating system or the driver declares a device lost; a teardown cannot
/// wait forever on a device hung without being removed, so it bounds its own thread's fence waits by a deadline
/// (<see cref="Deadline"/>). A device still busy at the deadline is neither drained nor lost: rather than release objects
/// under work still reading them, the teardown keeps the device, and everything its work may read, unreleased until the
/// process exits. Every later step that would release part of that closure asks <see cref="IsKept"/> first, and keeps it
/// too.
/// </summary>
public static class GpuTeardown {
    /// <summary>How long a teardown's drain waits for a device that has neither finished nor been proven lost: ten
    /// seconds, five times the two seconds Windows' timeout detection allows a device before removing it, so a device
    /// that stops making progress is removed (and proven lost) well within it. A default awaiting measurement: the
    /// longest legitimate teardown drain (a slow device under GPU-based validation, a long bake's last submission) sets
    /// its floor.</summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(seconds: 10);

    private static readonly Lock KeptGate = new();
    // Every closure kept until the process exits, with what owns it: held here so nothing finalizes or releases it.
    private static readonly List<(object Closure, string Owner)> KeptClosures = [];

    /// <summary>Drains <paramref name="device"/> for its teardown, bounded by <see cref="Deadline"/> from now.</summary>
    /// <param name="device">The device, or <see langword="null"/> for a host that publishes none.</param>
    /// <returns>How the drain ended; <see cref="GpuTeardownOutcome.Drained"/> for no device.</returns>
    public static GpuTeardownOutcome Drain(IGpuDeviceContext? device) =>
        Drain(deadline: WaitDeadline.Synchronous(budget: Deadline), device: device);
    /// <summary>Drains <paramref name="device"/> for its teardown, bounded by <paramref name="deadline"/>; a device it
    /// keeps (<see cref="GpuTeardownOutcome.Kept"/>) is kept until the process exits.</summary>
    /// <param name="device">The device, or <see langword="null"/> for a host that publishes none.</param>
    /// <param name="deadline">When the drain gives up on a device neither finished nor lost.</param>
    /// <returns>How the drain ended; <see cref="GpuTeardownOutcome.Drained"/> for no device.</returns>
    public static GpuTeardownOutcome Drain(IGpuDeviceContext? device, WaitDeadline deadline) =>
        ((device is null)
            ? GpuTeardownOutcome.Drained
            : Drain(closure: device, deadline: deadline, drain: static context => context.WaitIdle(), owner: "the graphics device"));
    /// <summary>Runs <paramref name="drain"/>, the wait for the device work <paramref name="closure"/>'s release must
    /// follow, with every fence wait it makes on the calling thread bounded by <paramref name="deadline"/>, and answers how
    /// it ended: it finished (<see cref="GpuTeardownOutcome.Drained"/>, also for a context already disposed), the device
    /// was proven lost (<see cref="GpuTeardownOutcome.DeviceLost"/>), or a fence wait reached the deadline
    /// (<see cref="GpuTeardownOutcome.Kept"/>), in which case <paramref name="closure"/> is kept until the process exits.
    /// A closure kept already answers <see cref="GpuTeardownOutcome.Kept"/> without draining.</summary>
    /// <typeparam name="TClosure">The closure's type.</typeparam>
    /// <param name="closure">What the release would free: a device, a compositor, a renderer.</param>
    /// <param name="drain">The drain, such as the device's <see cref="IGpuDeviceContext.WaitIdle"/>.</param>
    /// <param name="deadline">When the drain gives up on a device neither finished nor lost.</param>
    /// <param name="owner">Names the closure in the line a keep writes.</param>
    /// <returns>How the drain ended.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="closure"/>, <paramref name="drain"/> or
    /// <paramref name="owner"/> is <see langword="null"/>.</exception>
    public static GpuTeardownOutcome Drain<TClosure>(TClosure closure, Action<TClosure> drain, WaitDeadline deadline, string owner) where TClosure : class {
        ArgumentNullException.ThrowIfNull(argument: closure);
        ArgumentNullException.ThrowIfNull(argument: drain);
        ArgumentNullException.ThrowIfNull(argument: owner);

        if (IsKept(closure: closure)) {
            return GpuTeardownOutcome.Kept;
        }

        GpuTeardownOutcome outcome;

        using (var bound = GpuFenceWait.BoundBy(deadline: deadline)) {
            try {
                drain(obj: closure);
                outcome = GpuTeardownOutcome.Drained;
            } catch (GpuTeardownDeadlineException) {
                outcome = GpuTeardownOutcome.Kept;
            } catch (DeviceLostException) {
                outcome = GpuTeardownOutcome.DeviceLost;
            } catch (ObjectDisposedException) {
                // A context already disposed was drained by its own disposal: nothing it ran is left in flight.
                outcome = GpuTeardownOutcome.Drained;
            }
            // A wait that reached the deadline keeps the closure even where the code between it and here went on.
            if (bound.Reached) {
                outcome = GpuTeardownOutcome.Kept;
            }
        }

        if (outcome == GpuTeardownOutcome.Kept) {
            Keep(closure: closure, owner: owner);
        }

        return outcome;
    }
    /// <summary>Keeps <paramref name="closure"/> unreleased until the process exits, because a device's work may still
    /// read it: the obligation of <see cref="GpuTeardownOutcome.Kept"/>. Its owner must then release none of it, and asks
    /// <see cref="IsKept"/> before every release. Keeping a closure twice keeps it once.</summary>
    /// <param name="closure">What is kept.</param>
    /// <param name="owner">Names the closure in the diagnostics line the keep writes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="closure"/> or <paramref name="owner"/> is
    /// <see langword="null"/>.</exception>
    public static void Keep(object closure, string owner) {
        ArgumentNullException.ThrowIfNull(argument: closure);
        ArgumentNullException.ThrowIfNull(argument: owner);

        lock (KeptGate) {
            foreach (var (kept, _) in KeptClosures) {
                if (ReferenceEquals(objA: kept, objB: closure)) {
                    return;
                }
            }
            KeptClosures.Add(item: (closure, owner));
        }
        EngineDiagnostics.For(source: "Puck.Abstractions")?.WriteLine(value: $"[gpu: teardown keeps {owner} unreleased until the process exits: the device neither finished its queued work nor was proven lost by the teardown's deadline]");
    }
    /// <summary>Gets whether <paramref name="closure"/> is kept until the process exits (<see cref="Keep"/>), so its
    /// owner releases none of it.</summary>
    /// <param name="closure">The closure, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when it is kept.</returns>
    public static bool IsKept(object? closure) {
        if (closure is null) {
            return false;
        }

        lock (KeptGate) {
            foreach (var (kept, _) in KeptClosures) {
                if (ReferenceEquals(objA: kept, objB: closure)) {
                    return true;
                }
            }
        }

        return false;
    }
}
