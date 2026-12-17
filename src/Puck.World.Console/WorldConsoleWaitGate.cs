using System.Globalization;
using Puck.Commands;

namespace Puck.World;

/// <summary>
/// The console wire's TICK barrier: the state behind <c>world.wait</c>. It is armed by that verb with a release tick and
/// read by the issuing text session, so only that session's queued work AFTER a wait stays
/// queued until the world host has completed the requested number of ticks.
/// </summary>
/// <remarks>
/// The clock is the row's monotonic completed host-work counter, independent of replay rewinds and wall time.
/// Members run on the host pump. One instance serves a desktop's boot row; a multi-row host supplies one per row.
/// </remarks>
public sealed class WorldConsoleWaitGate {
    private bool m_armed;
    private uint m_epoch;
    private ulong m_releaseTick;
    // Every armed hold's release tick not yet reached, in arming order: the barriers NextRelease answers.
    private readonly List<ulong> m_releases = [];

    /// <summary>Gets the last completed host-work tick published to this gate.</summary>
    public ulong Tick { get; private set; }

    /// <summary>Holds only <paramref name="session"/> until this clock has completed the requested ticks. A session
    /// that settles results answers the arming line as the hold ends: with the release tick, or with a refusal when
    /// the clock was reset, the row stopped stepping (<see cref="ReleaseStalled"/>) or the session's answer deadline
    /// passed first.</summary>
    /// <param name="session">The issuing text session. Other sessions keep draining.</param>
    /// <param name="ticks">The number of ticks to wait, counted from the last completed tick.</param>
    /// <param name="standing">Names what stands while the ticks have not completed (a frame the host holds its tick for,
    /// a wait through the door), read once if the answer deadline passes first; <see langword="null"/> names
    /// nothing.</param>
    /// <returns>The earliest host-work tick that releases the session.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The tick count is zero.</exception>
    /// <exception cref="OverflowException">The release tick exceeds the clock range.</exception>
    public ulong Arm(TextCommandSession session, ulong ticks, Func<string?>? standing = null) {
        ArgumentNullException.ThrowIfNull(argument: session);
        ArgumentOutOfRangeException.ThrowIfZero(ticks);
        var from = Tick;
        var release = checked((from + ticks));
        var epoch = m_epoch;

        session.HoldWhile(
            hold: () => ((m_epoch == epoch) && (Tick < release)),
            released: deadlinePassed => {
                if (deadlinePassed) {
                    var cause = ((standing?.Invoke() is { } stands)
                        ? $"standing: {stands}"
                        : "the world is completing ticks slower than its rate");

                    return CommandResult.Error(output: string.Create(
                        provider: CultureInfo.InvariantCulture,
                        handler: $"[world.wait: this call's answer was due at tick {Tick}, before release tick {release}, so the session stopped waiting; {cause} — world.wait {release - Tick} in a call with a longer deadline waits out the rest]"
                    ));
                }

                return ((m_epoch == epoch)
                    ? new CommandResult(Output: string.Create(
                        provider: CultureInfo.InvariantCulture,
                        handler: $"[world.wait: {ticks} ticks from {from} — released at tick {Tick}]"
                    ))
                    : CommandResult.Error(output: string.Create(
                        provider: CultureInfo.InvariantCulture,
                        handler: $"[world.wait: released at tick {Tick}, before release tick {release} — the world stopped stepping or its clock was reset]"
                    )));
            }
        );
        m_armed = true;
        m_releaseTick = Math.Max(
            val1: m_releaseTick,
            val2: release
        );
        m_releases.Add(item: release);

        return release;
    }
    /// <summary>Returns the earliest release tick of an armed hold after <paramref name="completedTick"/>: the tick
    /// a fast-forwarding drive's burst must end on, so the held session drains at its release tick and not some
    /// ticks later (<c>WorldReplayTape.FastForwardBurstBefore</c>).</summary>
    /// <param name="completedTick">The last completed host-work tick.</param>
    /// <returns>The earliest such release tick, or <see langword="null"/> when no hold waits past
    /// <paramref name="completedTick"/>.</returns>
    public ulong? NextRelease(ulong completedTick) {
        ulong? next = null;

        foreach (var release in m_releases) {
            if ((release > completedTick) && ((next is not { } earliest) || (release < earliest))) {
                next = release;
            }
        }

        return next;
    }
    /// <summary>Publishes a completed host-work tick. Each waiting session checks its own deadline.
    /// A clock regression invalidates every previous deadline, including expiry not yet observed by the pump.</summary>
    /// <param name="tick">The monotonic count of completed host-work ticks.</param>
    public void PublishTick(ulong tick) {
        if (tick < Tick) {
            // Expiry clears m_armed before the command pump necessarily observes the old predicate.
            // A reset must invalidate that predicate too, or the lower clock can revive an expired wait.
            m_armed = false;
            m_epoch++;
            m_releaseTick = tick;
            m_releases.Clear();
        }
        Tick = tick;

        // A release reached is no longer a barrier.
        var kept = 0;

        for (var index = 0; (index < m_releases.Count); index++) {
            if (m_releases[index] > tick) {
                m_releases[kept++] = m_releases[index];
            }
        }
        m_releases.RemoveRange(index: kept, count: (m_releases.Count - kept));

        if (
            m_armed &&
            (tick >= m_releaseTick)
        ) {
            m_armed = false;
        }
    }
    /// <summary>Force-releases an armed hold whose release tick can no longer be reached — the row stopped
    /// advancing (paused, or an authored <c>rateHz</c> of 0) while a wait was armed, so <see cref="PublishTick"/>
    /// will never fire again to satisfy it on its own. A hold that can never complete must never be left hanging:
    /// this is what lets the held console stream behind it (including the very <c>world.rate resume</c> that would
    /// otherwise sit trapped behind its own release condition) keep draining.</summary>
    /// <returns><see langword="true"/> when a hold was actually released; <see langword="false"/> when nothing was
    /// armed (the ordinary case, checked every call so callers never need their own redundant guard).</returns>
    public bool ReleaseStalled() {
        if (!m_armed) {
            return false;
        }

        m_armed = false;
        m_releaseTick = Tick;
        m_epoch++;
        m_releases.Clear();

        return true;
    }
}
