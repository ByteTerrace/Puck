using System.Numerics;
using Puck.SdfVm;
using Puck.SdfVm.Views;

namespace Puck.World.Client;

/// <summary>
/// One seat's authored framings (<c>views.framings</c>, <see cref="WorldSeatFraming"/>): each frame the first row whose
/// <see cref="WorldSeatFraming.When"/> reads positive for the seat is the framing it holds, the row's camera program
/// resolves against the seat's own body pose, and the seat's camera eases onto it and back
/// (<see cref="WorldEasedFraming"/>) on the program's own dynamics, or the chase rig's where the program authors none.
/// A <c>$body</c> key in <c>when</c>, and in any bound operand of the row's program (a <c>selectProgram</c> key that
/// picks which station's camera a seat frames), reads the seat's body, so one row frames each seat that satisfies it
/// and no other, each from its own case.
/// Presentation only: nothing here feeds the simulation.
/// </summary>
public sealed class WorldSeatFramings {
    private readonly WorldEasedFraming m_ease = new(preserveLookOnRelease: true);
    private readonly WorldCameraRigCompiler.Cache m_rig = new();
    private WorldDefinition? m_definition;
    private WorldCameraProgram? m_program;
    private WorldSeatFraming? m_row;
    // What the last held row's program anchors on (a body by index, or a placement's inhabitant), the body that resolves
    // to at the last frame, and the fade radius, kept while the camera eases back out of it. A placement's inhabitant is
    // resolved every frame, since the census may seat it at another body while the row holds.
    private WorldCameraSubject? m_subject;
    private int m_subjectBody = -1;
    private float m_subjectRadius;

    /// <summary>Gets the id of the row the seat held at its last frame, or <see langword="null"/> when it held none.</summary>
    public string? Active => m_row?.Id;
    /// <summary>Gets how far the seat's camera stands toward the framing: 0 is its ordinary camera, 1 the framing.</summary>
    public float Weight => m_ease.Weight;
    /// <summary>Gets the camera program of the row the seat held at its last frame, or <see langword="null"/> when it
    /// held none.</summary>
    public WorldCameraProgram? Program => ((m_row is null) ? null : m_program);
    /// <summary>Gets the cut the held row's program reported at the last frame (<see cref="WorldCameraProgramOp.Cut"/>),
    /// or <see langword="null"/> when the seat held no row or its program cuts nothing.</summary>
    public SdfCameraCut? Cut { get; private set; }
    /// <summary>Gets the response the held row's framing eased on at the last frame: its program's own, or the chase
    /// rig's where it authors none.</summary>
    public SdfCameraDynamics Dynamics { get; private set; }
    /// <summary>Gets the body's opacity in the seat's own view as the framing leaves it (<see cref="Hide"/>), from hidden
    /// to solid; one while the eye stands clear of the head.</summary>
    public float BodyOpacity { get; private set; } = 1f;
    /// <summary>Gets the entity index of the body the framing fades as its eye nears it
    /// (<see cref="WorldSeatFraming.HideRadius"/>), or -1 when it fades none this frame.</summary>
    public int SubjectBody => ((SubjectOpacity < 1f) ? m_subjectBody : -1);
    /// <summary>Gets that body's opacity in the seat's view, from hidden to solid; one while the eye stands clear of it.</summary>
    public float SubjectOpacity { get; private set; } = 1f;

    /// <summary>Hides the body in the seat's own view as the framed eye comes into its head, by the one fade of a body by
    /// its eye (<see cref="WorldCameraViewTransition.Visibility"/>), so a framing whose eye stands at the face (a
    /// first-person view the player runs about in) shows no body looking down, and fades it back as the framing eases
    /// out.</summary>
    /// <param name="eye">The seat camera's eye after the framing blended it, in world units.</param>
    /// <param name="head">The body's first-person eye point, in world units, or <see langword="null"/> for a body whose
    /// camera authors none, which hides nothing.</param>
    /// <param name="hideRadius">The radius within which the body is hidden, in world units.</param>
    public void Hide(Vector3 eye, Vector3? head, float hideRadius) =>
        BodyOpacity = (((Weight > 0f) && (head is { } point)) ? WorldCameraViewTransition.Visibility(eye: eye, head: point, hideRadius: hideRadius) : 1f);

    // Select before resolving the chase so it uses the released framing's look on that same frame.
    internal Vector3? Select(WorldDefinition definition, WorldStateLease reads, bool enabled) {
        var wasFramed = (m_program is not null);
        var row = (enabled ? HoldingRow(definition: definition, reads: reads) : null);

        if (!ReferenceEquals(objA: row, objB: m_row) || !ReferenceEquals(objA: definition, objB: m_definition)) {
            // A row that cuts back releases at once and leaves the seat its own look (WorldSeatFraming.CutBack).
            if ((row is null) && (m_row is { CutBack: true })) {
                m_ease.CutBack();
            }

            m_row = row;
            m_definition = definition;
            m_program = ((row is null) ? null : WorldCameraPrograms.Find(definition: definition, name: row.Program));
            if ((row is not null) && (m_program is { } program)) {
                (m_subject, m_subjectRadius) = (((row.HideRadius > 0f) && (AnchoredBody(program: program) is { } subject))
                    ? (subject, row.HideRadius)
                    : (null, 0f));
            }
        }

        return ((enabled && wasFramed && (m_program is null)) ? m_ease.HeldDirection : null);
    }

    /// <summary>Advances the ease and blends the seat's camera by the selected framing.</summary>
    /// <param name="definition">The document the seat is routed to, whose <c>views.framings</c> rows and camera
    /// programs these are; a document that authors no row only eases back from the last framing held.</param>
    /// <param name="mirror">The routed authority's state mirror, which the programs' bound operands read.</param>
    /// <param name="reads">The seat's reads of that mirror, bound to the seat's body, which each row's
    /// <see cref="WorldSeatFraming.When"/> reads through.</param>
    /// <param name="domains">The guard the compiled programs map their bound operands through.</param>
    /// <param name="anchor">The seat's body pose, the reference a framing program's ops resolve against.</param>
    /// <param name="anchors">The seat's resolver a framing program's subjects are read through.</param>
    /// <param name="carriers">Which body inhabits a placement, for a program anchored on an inhabited placement whose
    /// body the framing fades.</param>
    /// <param name="chase">The chase rig's reported dynamics, which time the ease for a program that authors none.</param>
    /// <param name="look">The seat's live look, which turns a row's program where the row asks for it
    /// (<see cref="WorldSeatFraming.Look"/>).</param>
    /// <param name="deltaSeconds">The step of the world's presentation clock this frame, in seconds: the clock the
    /// bodies the framing blends between are placed on, so the ease keeps time with them.</param>
    /// <param name="eye">The seat camera's eye, blended in place.</param>
    /// <param name="target">The seat camera's target, blended in place.</param>
    /// <param name="fieldOfView">The seat camera's vertical field of view, in radians, blended in place.</param>
    /// <returns>The camera's near-plane distance, in world units: zero for the seat's own camera, the row's
    /// <see cref="WorldSeatFraming.Near"/> once framed, and the blend between while easing.</returns>
    /// <exception cref="ArgumentNullException">A reference argument is <see langword="null"/>.</exception>
    public float Apply(WorldDefinition definition, WorldStateMirror mirror, WorldStateLease reads, WorldValueDomainGuard domains, in SdfAnchor anchor, WorldAnchorResolver anchors, IWorldCarriers carriers, in SdfCameraDynamics chase, SdfCameraLook look, float deltaSeconds, ref Vector3 eye, ref Vector3 target, ref float fieldOfView) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: mirror);
        ArgumentNullException.ThrowIfNull(argument: reads);
        ArgumentNullException.ThrowIfNull(argument: domains);
        ArgumentNullException.ThrowIfNull(argument: carriers);

        if ((m_row is not { } row) || (m_program is not { } program)) {
            Cut = null;

            var released = m_ease.Apply(
                deltaSeconds: deltaSeconds,
                dynamics: SdfCameraDynamics.None,
                eye: ref eye,
                fieldOfView: ref fieldOfView,
                framing: null,
                target: ref target
            );

            Fade(anchors: anchors, carriers: carriers, eye: eye);

            return released;
        }

        var rig = m_rig.Resolve(anchors: anchors, definition: definition, domains: domains, interactive: row.Look, mirror: mirror, program: program);

        rig.Reads = reads;
        rig.Look = (row.Look ? look : default);

        var (frameEye, frameTarget, frameFieldOfView) = rig.Resolve(anchor: in anchor);

        Cut = rig.Cut;
        Dynamics = (rig.Dynamics.IsLive ? rig.Dynamics : chase);

        var subject = Subject(anchors: anchors, carriers: carriers);
        var near = m_ease.Apply(
            deltaSeconds: deltaSeconds,
            dynamics: Dynamics,
            eye: ref eye,
            fieldOfView: ref fieldOfView,
            framing: (frameEye, frameTarget, row.Near, frameFieldOfView),
            subject: ((subject is { } centre) ? (centre, m_subjectRadius) : null),
            target: ref target
        );

        Fade(anchors: anchors, carriers: carriers, eye: eye);

        return near;
    }

    // Fades the framed body as the blended eye nears its root, by the one fade of a body by an eye.
    private void Fade(WorldAnchorResolver anchors, IWorldCarriers carriers, Vector3 eye) =>
        SubjectOpacity = (((Weight > 0f) && (Subject(anchors: anchors, carriers: carriers) is { } centre))
            ? WorldCameraViewTransition.Visibility(eye: eye, head: centre, hideRadius: m_subjectRadius)
            : 1f);

    // The root of the body the held row's eye lives inside, or null when it names none or the body is not resolved: the
    // anchored body by index, or the body inhabiting the anchored placement this frame.
    private Vector3? Subject(WorldAnchorResolver anchors, IWorldCarriers carriers) {
        m_subjectBody = m_subject switch {
            WorldCameraSubject.Entity entity => entity.Index,
            WorldCameraSubject.Placement placement when carriers.TryInhabitantBody(index: out var inhabitant, placementId: placement.PlacementId) => inhabitant,
            _ => -1,
        };

        return (((m_subjectBody >= 0) && anchors(anchor: new WorldAnchor.Entity(Index: m_subjectBody), pose: out var pose)) ? pose.Position : null);
    }

    // What the program's first anchor rides when it is a body: an entity by index, or an inhabited placement root; null
    // for a program anchored on anything else.
    private static WorldCameraSubject? AnchoredBody(WorldCameraProgram program) {
        foreach (var operation in program.Operations) {
            if (operation is WorldCameraProgramOp.Anchor anchor) {
                return (anchor.Subject is WorldCameraSubject.Entity or WorldCameraSubject.Placement { ShapeId: null })
                    ? anchor.Subject
                    : null;
            }
        }

        return null;
    }

    // The first row, in document order, whose condition reads positive for the seat.
    private static WorldSeatFraming? HoldingRow(WorldDefinition definition, WorldStateLease reads) {
        if (definition.ViewsRaw?.Framings is not { Count: > 0 } rows) {
            return null;
        }

        for (var index = 0; (index < rows.Count); index++) {
            var row = rows[index];

            if (reads.Scalar(fallback: 0f, scalar: row.When) > 0f) {
                return row;
            }
        }

        return null;
    }
}
