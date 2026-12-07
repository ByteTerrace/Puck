using System.Numerics;
using Puck.Maths;
using Puck.SdfVm.Views;

namespace Puck.World.Client;

/// <summary>
/// A seat camera's eased move onto a framing and back: while a framing is supplied the camera eases from its ordinary
/// eye and look toward the framing's (<see cref="WorldFramingEase"/>), its eye along the straight line between them and
/// its look turning about the shortest arc between the two directions, and once none is supplied it eases back from
/// the last framing it held. The board view, a seat framing row and any other framing that replaces the chase camera
/// for a while blend through this one step. Presentation only.
/// </summary>
public sealed class WorldEasedFraming(bool preserveLookOnRelease = false) {
    private readonly WorldFramingEase m_ease = new();
    private SdfCameraDynamics m_dynamics;
    private Vector3 m_eye;
    private float m_fieldOfView;
    private bool m_held;
    private float m_near;
    private Vector3 m_target;

    /// <summary>Gets how far the camera stands toward the framing: 0 is the seat's ordinary camera, 1 the framing.</summary>
    public float Weight => m_ease.Weight;
    internal Vector3? HeldDirection { get; private set; }

    /// <summary>Makes the next release a cut: the camera returns to its own at once, with its own look, rather than easing
    /// back from the last framing held and keeping that framing's look.</summary>
    public void CutBack() {
        m_dynamics = SdfCameraDynamics.None;
        HeldDirection = null;
    }

    /// <summary>Advances the ease one frame and blends the camera toward the framing by it.</summary>
    /// <param name="framing">The framing to hold this frame (its eye and target in world units, its near-plane
    /// distance from the eye, and its vertical field of view in radians, or zero or less to keep the camera's own), or
    /// <see langword="null"/> to ease back to the camera from the last framing held.</param>
    /// <param name="dynamics">The response that times the ease while <paramref name="framing"/> is supplied; the ease
    /// back keeps the response it eased in on. <see cref="SdfCameraDynamics.None"/> cuts.</param>
    /// <param name="deltaSeconds">The frame step, in seconds.</param>
    /// <param name="eye">The camera's eye, blended in place.</param>
    /// <param name="target">The camera's target, blended in place.</param>
    /// <param name="fieldOfView">The camera's vertical field of view, in radians, blended in place.</param>
    /// <param name="subject">The body the framing's eye lives inside, if any: its centre and the radius within which
    /// the eye counts as inside it, in world units. While the eye stands beyond three times that radius the look the
    /// ease turns toward holds on the body, so the camera flies into it with it in frame, and it gives way to the
    /// framing's own look as the eye closes to within the radius, a band wide enough that the turn reads as a settle
    /// rather than a snap at the speed an eye closes on its body.</param>
    /// <returns>The camera's near-plane distance, in world units: zero for the seat's own camera, the framing's once
    /// framed, and the blend between while easing.</returns>
    public float Apply((Vector3 Eye, Vector3 Target, float Near, float FieldOfView)? framing, in SdfCameraDynamics dynamics, float deltaSeconds, ref Vector3 eye, ref Vector3 target, ref float fieldOfView, (Vector3 Center, float Radius)? subject = null) {
        if (framing is { } held) {
            m_eye = held.Eye;
            m_target = held.Target;
            m_near = held.Near;
            m_fieldOfView = held.FieldOfView;
            m_dynamics = dynamics;
            m_held = true;
        }

        if (!m_held) {
            return 0f;
        }

        var weight = m_ease.Step(
            deltaSeconds: deltaSeconds,
            dynamics: in m_dynamics,
            goal: ((framing is null) ? 0f : 1f)
        );

        if (weight <= 0f) {
            m_held = false;
            HeldDirection = null;

            return 0f;
        }

        var gaze = (target - eye);

        eye = Vector3.Lerp(value1: eye, value2: m_eye, amount: weight);
        if (preserveLookOnRelease && (framing is null)) {
            target = (eye + gaze);
        } else {
            // The look turns from the camera's own toward the framing's by the same weight the eye moves by, about the
            // shortest arc between them, at the length the two looks blend to. Blending the two targets as points
            // instead whips the look round wherever the moving eye passes near them.
            var framed = (m_target - m_eye);
            var reach = float.Lerp(value1: gaze.Length(), value2: framed.Length(), amount: weight);
            var turnedToSubject = false;

            if ((framing is not null) && (subject is { } body) && (body.Radius > 0f)) {
                var toBody = (body.Center - eye);
                var entered = VectorFunctions.Smoothstep(edge0: (3f * body.Radius), edge1: body.Radius, x: toBody.Length());

                framed = VectorFunctions.TurnToward(amount: entered, from: toBody, to: framed);
                turnedToSubject = true;
            }

            // Settled on the framing, the eye stands at its eye (Lerp at full weight) and the look holds its target as
            // authored, rather than one rebuilt from a turned direction and a length, which lands a float step away.
            target = (((weight >= 1f) && !turnedToSubject)
                ? m_target
                : (eye + (VectorFunctions.TurnToward(amount: weight, from: gaze, to: framed) * reach)));
            if (preserveLookOnRelease) {
                HeldDirection = (target - eye);
            }
        }
        if (m_fieldOfView > 0f) {
            fieldOfView = float.Lerp(value1: fieldOfView, value2: m_fieldOfView, amount: weight);
        }

        return (weight * m_near);
    }
}
