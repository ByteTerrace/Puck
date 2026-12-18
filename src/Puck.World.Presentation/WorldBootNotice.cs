using System.Diagnostics;
using System.Globalization;
using Puck.Hosting;
using Puck.Overlays;
using Puck.SdfVm;

namespace Puck.World;

/// <summary>
/// The words a world's wait is told in, to a player: what its residency waits on (<see cref="SdfResidencyWait"/>) as
/// the host's wait screen and the boot's notice say it, and how far it has come where that can be known. A shapes wait
/// counts down from the most mesh groups it has seen owing the frame, since a bake learns its groups as it goes.
/// </summary>
public sealed class WorldWaitWords {
    private int m_shapesOwedPeak;

    /// <summary>Returns a residency's wait in a player's words.</summary>
    /// <param name="wait">The wait.</param>
    /// <returns>The words, with the progress where it can be known.</returns>
    public HostWait Of(SdfResidencyWait wait) {
        if (wait.Kind != SdfResidencyWaitKind.Shapes) { m_shapesOwedPeak = 0; }

        switch (wait.Kind) {
            case SdfResidencyWaitKind.Shaders:
                return new HostWait(Activity: "Preparing shaders for this device", Done: wait.Built, Total: wait.Total, FirstStartWork: true);
            case SdfResidencyWaitKind.ShapesUnavailable:
                return new HostWait(Activity: "Some shapes could not be loaded");
            case SdfResidencyWaitKind.Shapes when (wait.Owed == 0):
                // The groups are baked. The draw still has to place and upload them.
                return new HostWait(Activity: "Placing the world's shapes");
            case SdfResidencyWaitKind.Shapes:
                m_shapesOwedPeak = Math.Max(val1: m_shapesOwedPeak, val2: wait.Owed);

                return new HostWait(Activity: "Building the world's shapes", Done: (m_shapesOwedPeak - wait.Owed), Total: m_shapesOwedPeak, FirstStartWork: true);
            case SdfResidencyWaitKind.Waking:
                return new HostWait(Activity: "Waking the world");
            case SdfResidencyWaitKind.Lighting:
                return new HostWait(Activity: "Lighting the world");
            default:
                return new HostWait(Activity: "Building the world");
        }
    }
}

/// <summary>
/// The boot's notice: once a first start's world shows, it can still be arriving for minutes (its shapes baking, its
/// pipelines translating), a world a player sees in part and mistakes for a hung one. While the boot's world does not
/// show whole (<see cref="WorldIterationClock.BootShowsWhole"/>) and its residency waits on shaders, shapes, its
/// waking or its lighting, the notice says so on the overlay's toast once a second (<see cref="OverlayToastStore"/>),
/// with how far it has come and the time since the process started, each publish renewing the toast; once the world
/// shows whole it says so once and the toast fades. The world draws on meanwhile: the notice delays nothing. A world
/// whose presentation composes no overlay has no toast, and its notice says nothing.
/// </summary>
/// <param name="iterations">The clock whose boot loop says when the world shows whole.</param>
/// <param name="toasts">The overlay's toast, or <see langword="null"/> where none is composed.</param>
/// <param name="waitingOn">The residency the first seat's view renders through.</param>
public sealed class WorldBootNotice(WorldIterationClock iterations, OverlayToastStore? toasts, Func<SdfWorldResidency> waitingOn) {
    private static readonly long Interval = Stopwatch.Frequency;

    private readonly WorldWaitWords m_words = new();
    private long m_next;
    private bool m_said;
    private bool m_done;

    /// <summary>Reads the boot after a produced frame, and publishes the notice when one is due.</summary>
    public void Observe() {
        if (m_done || (toasts is null)) { return; }
        if (iterations.BootShowsWhole) {
            m_done = true;
            if (m_said) { toasts.Publish(isError: false, message: "The world is ready"); }

            return;
        }

        var now = Stopwatch.GetTimestamp();

        if (now < m_next) { return; }
        m_next = (now + Interval);

        var wait = waitingOn().Wait;

        var words = m_words.Of(wait: wait);
        var elapsed = ((int)Puck.Abstractions.ProcessClock.SecondsAt(timestamp: now));

        m_said = true;
        toasts.Publish(isError: (wait.Kind == SdfResidencyWaitKind.ShapesUnavailable), message: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{words.Activity}{((words.Total > 0) ? $": {words.Done} of {words.Total}" : string.Empty)} - {(elapsed / 60)}:{(elapsed % 60):00}{(words.FirstStartWork ? ". A first start on this device takes longer." : string.Empty)}"));
    }
}
