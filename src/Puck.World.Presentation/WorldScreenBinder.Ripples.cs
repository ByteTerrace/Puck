using System.Diagnostics;
using Puck.SdfVm;
using Puck.World.Client;

namespace Puck.World;

public sealed partial class WorldScreenBinder {
    // The contacts the rippling openings show, and the presentation clock they and the idle waves run on.
    private readonly WorldOpeningRipples m_ripples = new();
    private readonly Stopwatch m_rippleClock = Stopwatch.StartNew();
    // The world's active bodies and the clock's seconds, read once a bind (BeginBind): the bodies at the first rippling
    // screen's ask, the seconds at the bind's start.
    private readonly List<int> m_rippleBodies = [];
    private int m_rippleCapacity;
    private bool m_rippleBodiesRead;
    private double m_rippleSeconds;

    /// <inheritdoc/>
    public void BeginBind() {
        m_rippleBodiesRead = false;
        m_rippleSeconds = m_rippleClock.Elapsed.TotalSeconds;
    }
    /// <inheritdoc/>
    /// <remarks>An opening ripples while it shows a session whose source authors <c>ripple</c>: its contacts are the bodies
    /// of the world that come within reach of its glass (<see cref="WorldOpeningRipples"/>).</remarks>
    public bool TryRippleOf(int screen, out SdfScreenRipple ripple) {
        var row = RowOf(screen: screen);

        if (
            (row is null) ||
            (ShownOf(screen: screen) is not WorldScreenSource.Session { Ripple: { } config })
        ) {
            ripple = default;

            return false;
        }

        // The world's active bodies, never every index of its capacity.
        // A source that names no active list offers no bodies to touch the glass.
        var stampSource = (m_anchors as IWorldStampSource);

        if (!m_rippleBodiesRead) {
            m_rippleBodies.Clear();
            m_rippleCapacity = 0;
            if (stampSource is not null) {
                stampSource.CopyActiveBodies(bodies: m_rippleBodies);
                m_rippleCapacity = stampSource.EntityCapacity;
            }
            m_rippleBodiesRead = true;
        }

        ripple = m_ripples.Advance(
            active: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_rippleBodies),
            bodies: m_anchors,
            capacity: m_rippleCapacity,
            config: config,
            halfHeight: row.HalfHeight,
            halfWidth: row.HalfWidth,
            origin: row.Origin,
            right: row.Right,
            screen: screen,
            seconds: m_rippleSeconds,
            stamps: stampSource,
            up: row.Up
        );

        return true;
    }
}
