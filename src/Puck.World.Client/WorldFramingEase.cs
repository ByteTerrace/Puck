using Puck.SdfVm.Views;

namespace Puck.World.Client;

/// <summary>
/// One eased value of a seat camera's framing, timed by a rig's reported dynamics: a second-order response toward the
/// goal each frame, settling exactly onto it once within a thousandth, and cutting straight to it when the rig reports
/// no dynamics. A bounded ease is a weight in [0, 1] between the seat's ordinary framing (0) and an engaged framing (1);
/// an unbounded one is any distance, such as how far a cut stands from the wall it now focuses (<see cref="Shift"/>).
/// Presentation only.
/// </summary>
/// <param name="bounded">Whether the value is a weight held in [0, 1].</param>
public sealed class WorldFramingEase(bool bounded = true) {
    // The weight within this of its goal settles onto it, so a finished ease is exactly the seat camera or the framing.
    private const float SettleEpsilon = 1e-3f;

    private SdfCameraDynamics m_cachedDynamics;
    private SecondOrderResponse m_cachedResponse;
    private bool m_hasCachedResponse;
    private float m_velocity;
    private float m_weight;

    /// <summary>Gets the eased weight, in [0, 1]: 0 is the seat's ordinary camera, 1 the engaged framing.</summary>
    public float Weight => m_weight;

    /// <summary>Advances the ease one frame toward <paramref name="goal"/>.</summary>
    /// <param name="dynamics">The seat rig's reported dynamics; <see cref="SdfCameraDynamics.None"/> cuts.</param>
    /// <param name="goal">The weight to ease toward, 0 or 1.</param>
    /// <param name="deltaSeconds">The frame step, in seconds.</param>
    /// <returns>The eased weight after the step.</returns>
    public float Step(in SdfCameraDynamics dynamics, float goal, float deltaSeconds) {
        if (!dynamics.IsLive) {
            m_weight = goal;
            m_velocity = 0f;
            m_hasCachedResponse = false;

            return m_weight;
        }

        if (
            !m_hasCachedResponse ||
            (m_cachedDynamics != dynamics)
        ) {
            m_cachedResponse = SecondOrderResponse.Create(
                dampingRatio: dynamics.Damping,
                frequencyHz: dynamics.Frequency,
                initialResponse: dynamics.Response
            );
            m_cachedDynamics = dynamics;
            m_hasCachedResponse = true;
        }

        var weight = m_weight;
        var velocity = m_velocity;

        SecondOrderResponse.Step(
            position: ref weight,
            propagator: m_cachedResponse.Propagator(deltaSeconds: deltaSeconds),
            target: goal,
            targetVelocity: 0f,
            targetVelocityGain: m_cachedResponse.TargetVelocityGain,
            velocity: ref velocity
        );

        if (MathF.Abs(x: (goal - weight)) < SettleEpsilon) {
            weight = goal;
            velocity = 0f;
        }

        m_weight = (bounded
            ? Math.Clamp(
                max: 1f,
                min: 0f,
                value: weight
            )
            : weight);
        m_velocity = velocity;

        return m_weight;
    }
    /// <summary>Moves the value by an amount and keeps its motion, so an ease whose goal is rebased (a cut that takes
    /// another wall) carries on from where it stood without a jump in value or speed.</summary>
    /// <param name="by">The amount; a bounded ease holds the result in [0, 1].</param>
    public void Shift(float by) {
        var value = (m_weight + by);

        m_weight = (bounded ? Math.Clamp(max: 1f, min: 0f, value: value) : value);
    }
}
