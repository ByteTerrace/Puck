using System.Runtime.CompilerServices;

namespace Puck.World.Client;

/// <summary>The render host's one sampling instant. The pump has collected <c>Elapsed</c> engine ticks.
/// <c>Remainder</c> includes a due step while the host produces beside it. All times use engine ticks.</summary>
/// <param name="Elapsed">The completed pump time.</param>
/// <param name="Remainder">The time earned since that boundary.</param>
/// <param name="Step">The width of a master step, or zero for an offline read.</param>
/// <param name="Pinned">Whether this frame shows exactly the delivered images.</param>
public readonly record struct WorldPresentationMoment(ulong Elapsed, ulong Remainder, ulong Step, bool Pinned);

/// <summary>Maps one frame's scheduled instant into the delivered intervals of the worlds it shows.
/// A stream has its own epoch and cadence. Only the presentation thread advances the clock. A producer's
/// arrival timestamp is diagnostic and does not place a body or camera.</summary>
public sealed class WorldPresentationClock {
    [SideTable(reason: "The reference clock and drift measured for each live stream belong to this presentation.")]
    private readonly ConditionalWeakTable<WorldSessionMirror, Timeline> m_peers = new();
    private readonly Timeline m_boot = new();
    private WorldPresentationMoment m_moment;
    private ulong m_frame;

    /// <summary>Starts a frame and returns the boot interval's presentation fraction.</summary>
    /// <param name="moment">The pump time sampled for the frame.</param>
    /// <param name="engineTick">The newest boot snapshot's time.</param>
    /// <param name="interval">The time between the two boot snapshots.</param>
    /// <returns>The boot pose fraction.</returns>
    public float Begin(WorldPresentationMoment moment, ulong engineTick, ulong interval) {
        m_moment = moment;
        m_frame++;
        return m_boot.Read(moment, m_frame, engineTick, interval, remote: false, span: null);
    }

    /// <summary>Returns this frame's fraction through a peer's latest delivered interval.</summary>
    /// <param name="mirror">The peer presented by a route or a window.</param>
    /// <returns>The same fraction for all reads of this interval in a frame.</returns>
    public float Fraction(WorldSessionMirror mirror) {
        ArgumentNullException.ThrowIfNull(mirror);

        return Fraction(mirror, mirror.EngineTick, mirror.StepTicks);
    }

    internal float Fraction(WorldSessionMirror mirror, ulong engineTick, ulong interval) {
        var timeline = m_peers.GetValue(mirror, static _ => new Timeline());
        var fraction = timeline.Read(m_moment, m_frame, engineTick, interval, mirror.Remote, mirror.DeliverySpan);
        mirror.RecordFraction(fraction);
        return fraction;
    }

    private sealed class Timeline {
        private ulong m_frame;
        private ulong m_host;
        private ulong m_end;
        private ulong m_width;
        private object? m_span;
        private double m_phase;
        private float m_fraction;

        public float Read(WorldPresentationMoment moment, ulong frame, ulong end, ulong width, bool remote, object? span) {
            if (moment.Pinned || moment.Step == 0 || width == 0) {
                m_width = 0;
                return 1f;
            }
            if (frame == m_frame && end == m_end && width == m_width && ReferenceEquals(span, m_span)) {
                return m_fraction;
            }

            var host = moment.Elapsed + moment.Remainder;
            var reset = m_width == 0 || host < m_host || end < m_end || !ReferenceEquals(span, m_span);
            var advanced = end != m_end;
            // Clock differences are small even in a long-running world. Preserve integer precision
            // until both epochs have been removed. Local delivery may finish on either side of a frame.
            var phase = reset ? 0d : (m_phase + (host - m_host) - (end - m_end));
            if (reset || (advanced && (phase < -(double)width || phase > 2d * width))) {
                phase = remote ? 0d : moment.Remainder;
            } else if (advanced && remote) {
                // Discipline the receiver clock gradually. A burst of early or late packets cannot
                // move a frame more than 1/32 interval relative to the sender's tick progression.
                phase -= Math.Clamp(phase / 16d, -(double)width / 32d, (double)width / 32d);
            }
            m_frame = frame;
            m_host = host;
            m_end = end;
            m_span = span;
            m_width = width;
            m_phase = phase;
            // The pump bounds unfinished work and already discards the time it sheds. When a
            // step is running beside presentation, continue the last displacement only through
            // that earned remainder. A separately paused or sampled peer holds its complete pose.
            var pending = !remote && moment.Remainder >= moment.Step && width == moment.Step;
            var limit = pending ? (double)moment.Remainder / width : 1d;
            m_fraction = (float)Math.Clamp(phase / width, 0d, limit);
            return m_fraction;
        }
    }
}
