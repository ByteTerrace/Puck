using System.Numerics;
using Puck.Physics;
using Puck.SdfVm;

namespace Puck.World.Client;

/// <summary>
/// The contacts of the openings that ripple (a window whose source authors <c>ripple</c>): a body whose collider
/// reaches an opening's glass, inside its outline, sends rings across it, and a body that passes through sends rings at
/// the authored crossing strength. Each opening keeps the last <see cref="SdfScreenRipple.Contacts"/> contacts; a contact
/// lasts the authored <see cref="WorldOpeningRipple.Lifetime"/> seconds. Presentation only: the contacts read the
/// bodies' render poses, colliders and presentation clock, and nothing in the simulation reads them.
/// </summary>
public sealed class WorldOpeningRipples {
    private readonly Dictionary<int, Opening> m_openings = [];

    /// <summary>Advances an opening to <paramref name="seconds"/> and returns its ripple: the contacts bodies made since
    /// the last call, the contacts still showing, and the authored ripple style. A call whose time is not past the last
    /// one makes no contact.</summary>
    /// <param name="screen">The opening's screen index.</param>
    /// <param name="origin">The glass's centre, in world space.</param>
    /// <param name="right">The unit axis the glass's U increases along.</param>
    /// <param name="up">The unit axis the glass's V decreases along.</param>
    /// <param name="halfWidth">The glass's half width, in metres.</param>
    /// <param name="halfHeight">The glass's half height, in metres.</param>
    /// <param name="bodies">The bodies' render poses, by entity index.</param>
    /// <param name="active">The entity indices that may resolve a pose, each below <paramref name="capacity"/>: the
    /// only ones read, beside those the opening read last time.</param>
    /// <param name="capacity">The count of entity indices the world holds.</param>
    /// <param name="seconds">The presentation clock, in seconds.</param>
    /// <param name="config">The authored ripple parameters for this opening.</param>
    /// <param name="stamps">Optional stamp source supplying each body's compiled collider bounds; when <see langword="null"/>
    /// or for a colliderless body, contact uses the body origin with zero radius plus <see cref="WorldOpeningRipple.Reach"/>.</param>
    /// <returns>The opening's ripple.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bodies"/> or <paramref name="config"/> is <see langword="null"/>.</exception>
    public SdfScreenRipple Advance(int screen, Vector3 origin, Vector3 right, Vector3 up, float halfWidth, float halfHeight, ISdfAnchorSource bodies, ReadOnlySpan<int> active, int capacity, double seconds, WorldOpeningRipple config, IWorldStampSource? stamps = null) {
        ArgumentNullException.ThrowIfNull(argument: bodies);
        ArgumentNullException.ThrowIfNull(argument: config);

        if (!m_openings.TryGetValue(
            key: screen,
            value: out var opening
        )) {
            opening = new Opening();
            m_openings[screen] = opening;
        }
        opening.Fit(capacity: capacity);

        if (seconds > opening.Seconds) {
            var normal = Vector3.Normalize(value: Vector3.Cross(
                vector1: right,
                vector2: up
            ));
            var wallGlass = (MathF.Abs(x: normal.Y) < 0.5f);

            // A body read last time that resolves no pose now (it left) forgets where it stood.
            foreach (var body in opening.Read) {
                if (!bodies.TryResolveAnchor(anchor: out _, anchorId: body)) {
                    opening.Distance[body] = float.NaN;
                    opening.Touching[body] = false;
                }
            }

            opening.Read.Clear();
            foreach (var body in active) {
                if (!bodies.TryResolveAnchor(
                    anchor: out var anchor,
                    anchorId: body
                )) {
                    opening.Distance[body] = float.NaN;
                    opening.Touching[body] = false;

                    continue;
                }

                opening.Read.Add(item: body);

                var (bodyLift, bodyRadius) = BodyExtent(body: body, scale: anchor.Scale, stamps: stamps);
                // A wall's glass is touched at the body's collider midpoint, a floor's or ceiling's at its foot.
                var lift = (wallGlass ? bodyLift : 0f);
                var margin = bodyRadius;
                var reach = (bodyRadius + config.Reach);
                var offset = ((anchor.Position + (Vector3.UnitY * lift)) - origin);
                var distance = Vector3.Dot(
                    vector1: offset,
                    vector2: normal
                );
                var across = Vector3.Dot(
                    vector1: offset,
                    vector2: right
                );
                var along = Vector3.Dot(
                    vector1: offset,
                    vector2: up
                );
                var inside = (
                    (MathF.Abs(x: across) <= (halfWidth + margin)) &&
                    (MathF.Abs(x: along) <= (halfHeight + margin))
                );
                var touching = (inside && (MathF.Abs(x: distance) <= reach));
                var previous = opening.Distance[body];
                var crossBound = MathF.Max(x: (2f * reach), y: 1e-3f);
                var crossed = (
                    inside &&
                    !float.IsNaN(f: previous) &&
                    ((previous < 0f) != (distance < 0f)) &&
                    (MathF.Abs(x: previous) <= crossBound)
                );

                if ((config.Lifetime > 0f) && (crossed || (touching && !opening.Touching[body]))) {
                    var strength = (crossed ? config.CrossStrength : config.TouchStrength);

                    if (strength > 0f) {
                        opening.Add(
                            seconds: seconds,
                            strength: strength,
                            u: Math.Clamp(
                                max: 1f,
                                min: 0f,
                                value: (0.5f + (0.5f * (across / halfWidth)))
                            ),
                            v: Math.Clamp(
                                max: 1f,
                                min: 0f,
                                value: (0.5f - (0.5f * (along / halfHeight)))
                            )
                        );
                    }
                }

                opening.Distance[body] = distance;
                opening.Touching[body] = touching;
            }

            opening.Seconds = seconds;
        }

        var style = new SdfScreenRippleStyle(
            ContactAmplitude: config.ContactAmplitude,
            Edge: config.Edge,
            Glow: config.Glow,
            GlowColor: ((config.GlowColor is { } color) ? ((Vector3)color) : Vector3.One),
            IdleAmplitude: config.IdleAmplitude,
            Lifetime: config.Lifetime,
            RingLength: config.RingLength,
            Speed: config.Speed
        );

        return new SdfScreenRipple(
            Clock: ((float)(seconds % SdfScreenRipple.ClockPeriod)),
            Contact0: opening.ContactAt(
                lifetime: config.Lifetime,
                seconds: seconds,
                slot: 0
            ),
            Contact1: opening.ContactAt(
                lifetime: config.Lifetime,
                seconds: seconds,
                slot: 1
            ),
            Contact2: opening.ContactAt(
                lifetime: config.Lifetime,
                seconds: seconds,
                slot: 2
            ),
            Contact3: opening.ContactAt(
                lifetime: config.Lifetime,
                seconds: seconds,
                slot: 3
            ),
            Style: style
        );
    }

    // Derives a body's vertical midpoint and lateral radius from its compiled collider girth scaled by its live scale.
    private static (float Lift, float Radius) BodyExtent(int body, float scale, IWorldStampSource? stamps) {
        if (stamps?.Collider(index: body) is not { } collider) {
            return (0f, 0f);
        }

        var (radius, top) = FixedColliderBounds.Girth(volumes: collider.Volumes);
        var factor = ((float.IsFinite(f: scale) && (scale > 0f)) ? scale : 1f);

        return ((((float)top) * 0.5f * factor), (((float)radius) * factor));
    }

    // One opening's memory: each body's last signed distance to the glass (NaN for none) and whether it touched, the
    // bodies the last advance read a pose for, and the contacts showing.
    // Both per-body columns grow with the world (Fit), a new body standing nowhere.
    private sealed class Opening {
        public List<int> Read { get; } = [];

        private readonly float[] m_u = new float[SdfScreenRipple.Contacts];
        private readonly float[] m_v = new float[SdfScreenRipple.Contacts];
        private readonly double[] m_start = new double[SdfScreenRipple.Contacts];
        private readonly float[] m_strength = new float[SdfScreenRipple.Contacts];
        private float[] m_distance = [];
        private bool[] m_touching = [];

        public float[] Distance => m_distance;
        public double Seconds { get; set; } = double.NegativeInfinity;
        public bool[] Touching => m_touching;

        public void Fit(int capacity) {
            var from = m_distance.Length;

            if (capacity <= from) { return; }
            Array.Resize(array: ref m_distance, newSize: capacity);
            Array.Resize(array: ref m_touching, newSize: capacity);
            m_distance.AsSpan(start: from).Fill(value: float.NaN);
        }

        // Records a contact in the slot that is empty or oldest.
        public void Add(double seconds, float strength, float u, float v) {
            var slot = 0;

            for (var candidate = 0; (candidate < SdfScreenRipple.Contacts); candidate++) {
                if (m_start[candidate] < m_start[slot]) {
                    slot = candidate;
                }
            }

            m_start[slot] = seconds;
            m_strength[slot] = strength;
            m_u[slot] = u;
            m_v[slot] = v;
        }
        public Vector4 ContactAt(double seconds, float lifetime, int slot) {
            var age = ((float)(seconds - m_start[slot]));

            return (((m_strength[slot] > 0f) && (lifetime > 0f) && (age >= 0f) && (age < lifetime))
                ? SdfScreenRipple.Contact(
                    age: age,
                    strength: m_strength[slot],
                    u: m_u[slot],
                    v: m_v[slot]
                )
                : default
            );
        }
    }
}
