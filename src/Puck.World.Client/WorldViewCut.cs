using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Maths;
using Puck.SdfVm;
using Puck.SdfVm.Views;
using Puck.SignedDistance.Queries;

namespace Puck.World.Client;

/// <summary>
/// <para>Places one view's cut (<see cref="SdfCameraCut"/>, a camera program's <c>cut</c> op): walks the view's centre
/// ray through the static field the client holds (<see cref="WorldQueryField.Crossings"/>), focuses the wall the
/// program asks for and returns the view's clip (<see cref="SdfViewClip"/>): the volume about the line of sight, from the
/// eye to just past that wall's far side, whose surfaces the view does not draw, so the walls before it are seen through
/// where they cross the line of sight and the ground beside it stays.</para>
/// <para>The focus holds its wall. Once a wall is focused, each frame's crossings are matched against where that wall's
/// far side should now stand along the ray, given how far the eye moved along it, and the wall stays focused while a
/// crossing stands within the cut's hold of that point: running toward it or turning through a few degrees keeps the cut
/// on the same wall, and the clip's depth tracks that wall exactly. The focus takes another wall only when its wall
/// leaves the line (no crossing within the hold), when the program asks for another surface, or when a wall the focus
/// fell short of comes onto the line; each such change moves the goal, and the depth eases from where it stood to the
/// new goal on the program's dynamics (<see cref="WorldFramingEase.Shift"/>), so no change cuts.</para>
/// <para>Presentation only: the field is the static geometry the client was delivered, so a cut sees through walls and
/// never discloses an entity the authority has not sent; nothing here feeds the simulation.</para>
/// </summary>
public sealed class WorldViewCut {
    /// <summary>The most crossings one walk records, and so the deepest surface a cut reaches.</summary>
    public const int MaxCrossings = 8;

    private readonly WorldFramingEase m_ease = new(bounded: false);
    private WorldFieldAnswer<CrossingQuery, Crossed> m_answer;
    // The wall the focus holds: its index among the last walk's crossings, its far side along the last ray, and the eye
    // and direction that ray was walked from.
    private bool m_focused;
    private int m_index;
    private float m_exit;
    private Vector3 m_eye;
    private Vector3 m_forward;
    private int m_surface;
    // Whether this frame changed the focus, so the goal's move is eased rather than tracked.
    private bool m_refocused;

    /// <summary>Gets the clip's depth, in metres from the eye along the view's forward axis, the latest frame placed: zero
    /// with no cut.</summary>
    public float Depth { get; private set; }
    /// <summary>Gets the depth, in metres, the latest frame's cut is heading to: the focused wall's far side plus the skin,
    /// before the ease, scaled by the cut's weight.</summary>
    public float Goal { get; private set; }
    /// <summary>Gets how many crossings the latest walk found.</summary>
    public int Crossings { get; private set; }
    /// <summary>Gets the latest frame's cut as the program reported it, or <see langword="null"/> with none.</summary>
    public SdfCameraCut? Cut { get; private set; }

    /// <summary>Places this frame's cut and returns the view's clip.</summary>
    /// <param name="field">The static field the centre ray is walked through, or <see langword="null"/> for none, which
    /// cuts nothing.</param>
    /// <param name="eye">The view's eye, in world units.</param>
    /// <param name="forward">The view's centre ray direction; any length but zero.</param>
    /// <param name="cut">The program's cut, or <see langword="null"/> when the program frames no cut.</param>
    /// <param name="weight">How far the view stands toward the program that cuts, in [0, 1] (a framing's ease): the goal
    /// scales by it, so a cut eases in and out with the framing that carries it.</param>
    /// <param name="dynamics">The response a change of focus eases on; <see cref="SdfCameraDynamics.None"/> cuts.</param>
    /// <param name="deltaSeconds">The frame step, in seconds.</param>
    /// <returns>The view's clip: the cut's depth from the eye along the view's forward axis and its radius and spread, or
    /// the default, which clips nothing, with no cut.</returns>
    public SdfViewClip Apply(WorldQueryField? field, Vector3 eye, Vector3 forward, SdfCameraCut? cut, float weight, in SdfCameraDynamics dynamics, float deltaSeconds) {
        var goal = 0f;
        var length = forward.Length();

        Cut = cut;
        Crossings = 0;
        if ((cut is { Surface: > 0 } asked) && (field is not null) && (length > 0f) && float.IsFinite(f: length) && (weight > 0f) && (asked.Reach > 0f)) {
            var unit = (forward / length);
            var crossed = m_answer.Ask(asked: new CrossingQuery(Field: field, Eye: eye, Forward: unit, Reach: asked.Reach));

            Crossings = crossed.Count;
            if (Focus(asked: in asked, crossings:((ReadOnlySpan<SdfRayCrossing>)crossed.Items)[..crossed.Count], eye: eye, forward: unit) is { } exit) {
                goal = (Math.Clamp(max: 1f, min: 0f, value: weight) * MathF.Max(x: 0f, y: (exit + MathF.Max(x: 0f, y: asked.Skin))));
            }
        } else {
            m_focused = false;
            m_refocused = true;
        }
        // A goal that moved because the focus changed (or the cut came or went) eases from where the near plane stood;
        // one that moved with its wall, or with the weight, does not.
        if (m_refocused) {
            m_ease.Shift(by: (Goal - goal));
            m_refocused = false;
        }
        Goal = goal;
        Depth = MathF.Max(x: 0f, y: (goal + m_ease.Step(deltaSeconds: deltaSeconds, dynamics: in dynamics, goal: 0f)));

        return ((Depth > 0f) && (cut is { } placed))
            ? new SdfViewClip(Depth: Depth, Radius: MathF.Max(x: 0f, y: placed.Radius), Spread: MathF.Max(x: 0f, y: placed.Spread))
            : default;
    }
    /// <summary>Returns the latest frame's cut in one line, for the seat camera's read-back.</summary>
    /// <returns>The line.</returns>
    public string Describe() => string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"cut={(Cut?.Surface ?? 0)} cutDepth={Depth:0.###} cutGoal={Goal:0.###} crossings={Crossings} focused={(m_focused ? (m_index + 1) : 0)}");

    // The far side, in metres along the ray, of the wall the cut focuses this frame, or null for none: the held wall
    // where a crossing still stands within the hold of where it should, else the asked surface (or the last wall the ray
    // crosses, short of it).
    private float? Focus(in SdfCameraCut asked, ReadOnlySpan<SdfRayCrossing> crossings, Vector3 eye, Vector3 forward) {
        // A crossing the walk ended inside has no far side to cut past; the cut stands before it.
        var closed = crossings.Length;

        while ((closed > 0) && crossings[closed - 1].Open) {
            closed--;
        }

        var wanted = Math.Min(val1: asked.Surface, val2: MaxCrossings);

        if (m_focused && (asked.Surface == m_surface)) {
            var predicted = (m_exit - Vector3.Dot(vector1: (eye - m_eye), vector2: m_forward));
            var best = -1;
            var bestMiss = float.PositiveInfinity;

            for (var index = 0; (index < closed); index++) {
                var miss = MathF.Abs(x: (((float)crossings[index].Exit) - predicted));

                if (miss < bestMiss) {
                    best = index;
                    bestMiss = miss;
                }
            }
            // The held wall stands unless it left the line, or the focus fell short of the asked surface and the line now
            // crosses enough walls to reach it.
            if ((best >= 0) && (bestMiss <= MathF.Max(x: 0f, y: asked.Hold)) && !((best < (wanted - 1)) && (closed > (best + 1)))) {
                return Hold(eye: eye, forward: forward, index: best, exit: (float)crossings[best].Exit, surface: asked.Surface);
            }
        }

        m_refocused = true;
        if (closed == 0) {
            m_focused = false;
            return null;
        }

        var chosen = (Math.Min(val1: wanted, val2: closed) - 1);

        return Hold(eye: eye, forward: forward, index: chosen, exit: (float)crossings[chosen].Exit, surface: asked.Surface);
    }
    private float Hold(Vector3 eye, Vector3 forward, int index, float exit, int surface) {
        m_focused = true;
        m_index = index;
        m_exit = exit;
        m_eye = eye;
        m_forward = forward;
        m_surface = surface;

        return exit;
    }

    // Up to MaxCrossings crossings, inline, so a held answer allocates nothing.
    [InlineArray(MaxCrossings)]
    private struct CrossingBuffer {
        private SdfRayCrossing m_first;
    }
    private struct Crossed {
        public int Count;
        public CrossingBuffer Items;
    }
    // One walk of the centre ray. A held walk answers only the same eye, direction and reach over the same field, bit for
    // bit: a still view walks once, and a moving one walks every frame, which costs one interval march.
    private readonly record struct CrossingQuery(WorldQueryField Field, Vector3 Eye, Vector3 Forward, float Reach) : IWorldFieldQuery<CrossingQuery, Crossed> {
        public static WorldFieldQueryFamily Family => WorldFieldQueryWork.Crossings;

        public bool Covers(in CrossingQuery asked, in Crossed held) => (this == asked);
        public bool TryProject(in CrossingQuery asked, in Crossed held, out Crossed answer) {
            answer = held;

            return false;
        }
        public Crossed March() {
            var crossed = new Crossed();

            crossed.Count = Field.Crossings(
                crossings: crossed.Items,
                dir: FixedVector3.FromVector3(value: Forward),
                maxDist: FixedQ4816.FromDouble(value: Reach),
                origin: FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: Eye))
            );

            return crossed;
        }
    }
}
