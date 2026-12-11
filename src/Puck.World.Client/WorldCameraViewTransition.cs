using System.Globalization;
using System.Numerics;
using Puck.SdfVm.Views;

namespace Puck.World.Client;

/// <summary>One seat's deliberate view choice, optional clearance hysteresis and continuous first-person move.
/// Only presentation owns this state; a world requests a view through its camera program's state binding.</summary>
public sealed class WorldCameraViewTransition {
    private bool? m_override;
    private bool? m_autoOverride;
    private bool m_automaticFirst;
    private float m_dwell;
    private float m_progress;

    /// <summary>The current requested view, including an explicit choice before the next presented frame.</summary>
    public bool FirstPerson => (m_override ?? RequestedFirst);
    /// <summary>The last frame's resolved request.</summary>
    public bool RequestedFirst { get; private set; }
    /// <summary>The eased fraction of the path from third to first person.</summary>
    public float Blend => (m_progress * m_progress * (3f - (2f * m_progress)));
    /// <summary>Whether this frame uses first-person look semantics.</summary>
    public bool LookFirstPerson => (FirstPerson || (m_progress > 0f));
    /// <summary>The independent room behind the authored eye, in full-size metres, as the last frame's automatic pull-in
    /// measured it; <see cref="float.NaN"/> on a frame nothing read it (<see cref="ReadsRoom"/>).</summary>
    public float Room { get; private set; }

    /// <summary>Sets first or third person; null restores the program and automatic preference.</summary>
    public void SetView(bool? first) => m_override = first;
    /// <summary>Sets automatic pull-in; null restores the portable/author preference.</summary>
    public void SetAutomatic(bool? enabled) => m_autoOverride = enabled;
    /// <summary>Resolves the session, portable and author automatic preference, in that order; always off where the
    /// world authors no automatic policy.</summary>
    public bool Automatic(WorldSeatViewControl control, WorldSeatCameraFeel feel) =>
        ((control.AutoFirstPerson is { } policy) && (m_autoOverride ?? feel.AutoFirstPerson ?? policy.Enabled));

    /// <summary>Drops transient presentation state when this seat no longer frames its body.</summary>
    public void Reset() {
        m_automaticFirst = false;
        m_dwell = 0f;
        m_progress = 0f;
        RequestedFirst = false;
    }

    /// <summary>Returns whether <see cref="Advance"/> reads the room this frame: only the automatic pull-in's hysteresis
    /// does, so a caller measures the room (a sweep of the field) only when this answers <see langword="true"/>.</summary>
    /// <param name="authored">The program's authored first-person destination.</param>
    /// <param name="automatic">The world's automatic pull-in policy, or <see langword="null"/> for none.</param>
    /// <param name="enabled">Whether the seat's automatic preference is on.</param>
    /// <returns>Whether the room decides anything this frame.</returns>
    public bool ReadsRoom(in SdfCameraFirstPerson authored, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] WorldCameraAutoFirstPerson? automatic, bool enabled) =>
        (enabled && (automatic is not null) && !m_override.HasValue && !authored.Active);

    /// <summary>Steps the request and transition. Clearance is measured at the head independently of the
    /// current camera, so being in first person cannot manufacture its own reason to remain there.</summary>
    /// <param name="authored">The program's authored first-person destination.</param>
    /// <param name="automatic">The world's automatic pull-in policy, or <see langword="null"/> for none.</param>
    /// <param name="enabled">Whether the seat's automatic preference is on.</param>
    /// <param name="room">The room behind the authored eye, in full-size metres; read only where
    /// <see cref="ReadsRoom"/> answers <see langword="true"/>, and <see cref="float.NaN"/> may stand for it elsewhere.</param>
    /// <param name="deltaSeconds">The frame step, in seconds.</param>
    public void Advance(in SdfCameraFirstPerson authored, WorldCameraAutoFirstPerson? automatic, bool enabled,
        float room, float deltaSeconds) {
        Room = room;
        var dt = (float.IsFinite(deltaSeconds) ? MathF.Max(0f, deltaSeconds) : 0f);
        if (!ReadsRoom(authored: in authored, automatic: automatic, enabled: enabled)) {
            m_automaticFirst = false;
            m_dwell = 0f;
        } else {
            var qualifies = (m_automaticFirst ? (room > automatic.ExitDistance) : (room < automatic.EntryDistance));
            m_dwell = (qualifies ? (m_dwell + dt) : 0f);
            if (m_dwell >= (m_automaticFirst ? automatic.ExitSeconds : automatic.EntrySeconds)) {
                m_automaticFirst = !m_automaticFirst;
                m_dwell = 0f;
            }
        }
        RequestedFirst = (m_override ?? (authored.Active || m_automaticFirst));
        m_progress = Math.Clamp(m_progress + ((RequestedFirst ? dt : -dt) / authored.TransitionSeconds), 0f, 1f);
    }

    /// <summary>Moves the chase boom into the authored eye while retaining its heading. The pivot migrates to
    /// the eye as the boom retracts; the look target stays ahead, including when the remaining boom is zero.</summary>
    public void Apply(Vector3 head, Vector3 forward, float hideRadius, ref Vector3 eye, ref Vector3 target, ref float opacity) {
        var blend = Blend;
        if (blend <= 0f) {
            return;
        }
        var thirdOffset = (target - eye);
        var thirdForward = ((thirdOffset.LengthSquared() > 1e-8f) ? Vector3.Normalize(thirdOffset) : forward);
        var sightline = Vector3.Normalize(Vector3.Lerp(thirdForward, forward, blend));
        eye = Vector3.Lerp(eye, head, blend);
        target = (eye + sightline);
        opacity = MathF.Min(opacity, Visibility(eye: eye, head: head, hideRadius: hideRadius));
    }
    /// <summary>Returns how much of the body an eye near its head shows: hidden within the hide radius of the head,
    /// easing to solid at twice it. The one fade of a body by its eye, which the first-person transition and a framing
    /// that brings the eye into the head both apply.</summary>
    /// <param name="eye">The eye, in world units.</param>
    /// <param name="head">The body's first-person eye point, in world units.</param>
    /// <param name="hideRadius">The radius within which the body is hidden, in world units; zero or less hides nothing.</param>
    /// <returns>The body's opacity, from zero (hidden) to one (solid).</returns>
    public static float Visibility(Vector3 eye, Vector3 head, float hideRadius) {
        if (!(hideRadius > 0f)) {
            return 1f;
        }

        var visible = Math.Clamp((Vector3.Distance(eye, head) - hideRadius) / hideRadius, 0f, 1f);

        return (visible * visible * (3f - (2f * visible)));
    }

    /// <summary>The view request, transition and automatic hysteresis read-back.</summary>
    public string Describe() => string.Create(CultureInfo.InvariantCulture,
        $"view={(FirstPerson ? "first" : "third")} viewSource={(m_override.HasValue ? "player" : (m_automaticFirst ? "clearance" : "program"))} transition={Blend:0.###} room={Room:0.###} dwell={m_dwell:0.###}");
}
