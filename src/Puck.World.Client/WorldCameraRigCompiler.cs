using System.Numerics;
using Puck.SdfVm;
using Puck.SdfVm.Views;
using Puck.World.Client;

namespace Puck.World;

/// <summary>A compiled camera program bound to a live document — the seam between the authored
/// <see cref="WorldCameraProgram"/> vocabulary and the document-blind evaluator in <c>Puck.SdfVm.Views</c>.</summary>
public interface IWorldCameraProgramRig : ISdfCameraRig {
    /// <summary>Gets or sets the live look sample folded into an interactive program's orbit, in radians. Inert on a
    /// program compiled non-interactive (a named camera renders its authored angles unchanged).</summary>
    SdfCameraLook Look { get; set; }
    /// <summary>Gets or sets the group spread an authored <see cref="WorldCameraProgramOp.Offset.SpreadPullback"/>
    /// widens by. Inert for a program authoring no pullback.</summary>
    float Spread { get; set; }
    /// <summary>Gets or sets the reads a bound operand keyed <c>$body</c> (<see cref="StateBinding.BodyKey"/>) resolves
    /// through, bound to the body the program frames, such as a seat framing's own body; <see langword="null"/> reads
    /// every operand through the mirror alone, where such a key names no body and reads its fallback.</summary>
    WorldStateLease? Reads { get; set; }
    /// <summary>Gets the response the last resolve reported (the program's
    /// <see cref="WorldCameraProgramOp.Dynamics"/>, or <see cref="SdfCameraDynamics.None"/>).</summary>
    SdfCameraDynamics Dynamics { get; }
    /// <summary>Gets the chase clearance the last resolved program reported, or <see langword="null"/> when it authors
    /// none.</summary>
    SdfCameraClearance? Clearance { get; }
    /// <summary>Gets the first-person destination reported by the resolved program.</summary>
    SdfCameraFirstPerson? FirstPerson { get; }
    /// <summary>Gets the cut through the walls on the centre ray the last resolved program reported, or
    /// <see langword="null"/> when it authors none.</summary>
    SdfCameraCut? Cut { get; }

    /// <summary>Gets or sets the resolver a subject naming a drawn thing (a placement, a body, a seat's body) is read
    /// through every frame: the caller's own scope over the one anchor resolver, so the program frames the thing where
    /// the caller's frame draws it. A subject it resolves nothing for this frame holds the pose it last resolved, and
    /// the program's reference before it has resolved one.</summary>
    WorldAnchorResolver Anchors { get; set; }
}
/// <summary>Compiles an authored camera program into one presentation rig: authored ops become
/// <see cref="SdfCameraOp"/>s, authored subjects and state bindings become per-frame slots this rig refills — a
/// bound operand from its <see cref="WorldStateMirror"/> slot, eased by default and stored truth with
/// <c>.$target</c>, a subject naming a drawn thing through the caller's <see cref="WorldAnchorResolver"/> — and the walk itself belongs to
/// <see cref="SdfCameraProgramEvaluator"/>, which parses no document.</summary>
public static class WorldCameraRigCompiler {
    /// <summary>Returns the program's authored eye or pivot position, for a caller that narrates or places a camera
    /// row rather than framing one — the orbit's resolved offset from its pivot, the offset op's raw value, or the
    /// origin for a program authoring neither.</summary>
    /// <param name="program">The authored program.</param>
    /// <returns>The authored position.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> is <see langword="null"/>.</exception>
    public static Vector3 AuthoredPosition(WorldCameraProgram program) {
        ArgumentNullException.ThrowIfNull(argument: program);

        if (program.OrbitOp is { } orbit) {
            // A bound angle has no authored position to narrate; its literal (or the rest angle) stands in.
            return ((orbit.PivotOffset?.Value ?? Vector3.Zero) + OrbitRig.Offset(
                distance: orbit.Distance,
                pitch: (orbit.Pitch.Value.Literal ?? 0f),
                yaw: (orbit.Yaw.Value.Literal ?? 0f)
            ));
        }

        return (program.OffsetOp?.Value.Value ?? Vector3.Zero);
    }
    /// <summary>Compiles an authored camera program.</summary>
    /// <param name="program">The authored op list.</param>
    /// <param name="definition">The document this program's state bindings, curves, dynamics rows, and blend names
    /// resolve against.</param>
    /// <param name="interactive">Whether the program's orbit op and facing look-at fold in <see cref="IWorldCameraProgramRig.Look"/> —
    /// true for the seat rig a joined seat steers, false for an authored camera that renders its own angles.</param>
    /// <param name="mirror">The state mirror whose registered slots the program's bound operands read each
    /// frame.</param>
    /// <param name="domains">The guard that holds the last valid value of a bound operand and reports its transitions.</param>
    /// <param name="anchors">The resolver the program's subjects that name a drawn thing are read through every frame
    /// (<see cref="IWorldCameraProgramRig.Anchors"/>): the caller's scope over <see cref="WorldAnchorPoses"/>.</param>
    /// <returns>A fresh presentation rig.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static IWorldCameraProgramRig Compile(WorldCameraProgram program, WorldDefinition definition, WorldStateMirror mirror, WorldValueDomainGuard domains, WorldAnchorResolver anchors, bool interactive = false) {
        ArgumentNullException.ThrowIfNull(argument: anchors);
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: domains);
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: mirror);

        var translation = new Translation(
            definition: definition,
            interactive: interactive
        );

        _ = translation.Translate(program: program);

        return new CompiledRig(
            anchors: anchors,
            domains: domains,
            mirror: mirror,
            scalarSources: translation.ScalarSources,
            set: new SdfCameraProgramSet(Programs: translation.Programs),
            subjectSources: translation.SubjectSources
        );
    }

    /// <summary>One compiled-rig cache slot: <see cref="Resolve"/> recompiles only when the authored program
    /// instance or a definition collection <see cref="Compile"/> reads has been replaced. Dynamics coefficients, a Path
    /// op's compiled curve, and Blend/Select program references are baked in at translate time, so every collection
    /// they resolve against (<c>cameras</c>, <c>curves</c>, <c>dynamics</c>, and <c>views</c> for the seat/camera rig
    /// names) is part of the key. KEEP IN SYNC: only each section's own compose path may reuse its list's reference
    /// across deliveries; anything that clones one unconditionally defeats this check.</summary>
    public sealed class Cache {
        private IReadOnlyList<WorldCamera>? m_cameras;
        // The code the rig compiled under: a hot-reload edit to the compiler recompiles every rig on its next resolve.
        private int m_codeRevision;
        private IReadOnlyList<WorldCurveRow>? m_curves;
        private WorldValueDomainGuard? m_domains;  // unset until the first compile
        private IReadOnlyList<DynamicsRow>? m_dynamics;
        private bool m_interactive;
        private WorldStateMirror? m_mirror;
        private WorldCameraProgram? m_program;
        private IWorldCameraProgramRig? m_rig;
        private WorldViewDefaults? m_views;

        /// <summary>Gets the revision of the compiled camera program, moved whenever the cache replaces it.</summary>
        public long Revision { get; private set; }

        /// <summary>Returns the cached rig retargeted at the live document, or a fresh <see cref="Compile"/> when
        /// any input it read has moved.</summary>
        /// <param name="program">The authored op list.</param>
        /// <param name="definition">The current live document.</param>
        /// <param name="mirror">The state mirror the program's bound operands read through (see
        /// <see cref="Compile"/>).</param>
        /// <param name="interactive">Whether the program's orbit op and facing look-at fold in the live look (see
        /// <see cref="Compile"/>).</param>
        /// <param name="domains">The guard that holds the last valid value of a bound operand and reports its transitions;
        /// a different guard compiles the rig again, since the rig keeps the one it compiled with.</param>
        /// <param name="anchors">The resolver the program's subjects are read through (see <see cref="Compile"/>), set on
        /// the rig every resolve.</param>
        /// <returns>The rig.</returns>
        /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
        public IWorldCameraProgramRig Resolve(WorldCameraProgram program, WorldDefinition definition, WorldStateMirror mirror, WorldValueDomainGuard domains, WorldAnchorResolver anchors, bool interactive = false) {
            ArgumentNullException.ThrowIfNull(argument: anchors);
            ArgumentNullException.ThrowIfNull(argument: definition);
            ArgumentNullException.ThrowIfNull(argument: domains);
            ArgumentNullException.ThrowIfNull(argument: program);
            ArgumentNullException.ThrowIfNull(argument: mirror);

            if (
                (m_rig is { } rig) &&
                (m_interactive == interactive) &&
                (m_codeRevision == Puck.Abstractions.CodeRevision.Current) &&
                ReferenceEquals(
                objA: m_domains,
                objB: domains
            ) &&
                ReferenceEquals(
                objA: m_mirror,
                objB: mirror
            ) &&
                ReferenceEquals(
                objA: m_program,
                objB: program
            ) &&
                ReferenceEquals(
                objA: m_cameras,
                objB: definition.Cameras
            ) &&
                ReferenceEquals(
                objA: m_curves,
                objB: definition.Curves
            ) &&
                ReferenceEquals(
                objA: m_dynamics,
                objB: definition.Dynamics
            ) &&
                ReferenceEquals(
                objA: m_views,
                objB: definition.ViewsRaw
            )
            ) {
                rig.Anchors = anchors;

                return rig;
            }

            Revision++;
            m_codeRevision = Puck.Abstractions.CodeRevision.Current;
            m_cameras = definition.Cameras;
            m_curves = definition.Curves;
            m_domains = domains;
            m_dynamics = definition.Dynamics;
            m_interactive = interactive;
            m_mirror = mirror;
            m_program = program;
            m_views = definition.ViewsRaw;
            // A compile that throws leaves no rig, so the next resolve compiles again rather than returning the old one.
            m_rig = null;
            m_rig = Compile(
                anchors: anchors,
                definition: definition,
                domains: domains,
                interactive: interactive,
                mirror: mirror,
                program: program
            );

            return m_rig;
        }
    }

    // One per-frame scalar slot's source: the authored binding whose mirror slot it reads (null for none), or the
    // group-spread widening an offset op's pullback applies. Exactly one arm is live per slot.
    // A bound or keyed operand, read through the mirror each frame; an angle's keys turn along the shorter arc. Every
    // operand the document binds or keys names its field (WorldValueFields) and site, and is mapped into the field's
    // domain as it is read, so no value a row strays to or a key blends to reaches the evaluator outside it.
    private readonly record struct ScalarSource(BindableScalar? Value, float Fallback, float SpreadPullback, bool IsAngle = false, WorldValueField? Field = null, WorldValueSite Site = default);
    // One per-frame subject slot's source — an authored subject other than the program's own reference pose. A subject
    // naming a drawn thing carries the anchor it resolves through; a bound point names the scalar slots its three axes
    // read, which Refresh fills before it places the subject.
    private readonly record struct SubjectSource(WorldCameraSubject Subject, WorldAnchor? Anchor = null, int X = -1, int Y = -1, int Z = -1);
    // The authored-to-IR walk. Programs are keyed by authored name so a blend that reaches the same program twice
    // (and a cycle the validator would have refused) compiles to one entry rather than recursing forever.
    private sealed class Translation(WorldDefinition definition, bool interactive) {
        private readonly Dictionary<string, int> m_indexByName = new(comparer: StringComparer.Ordinal);

        public List<SdfCameraProgram> Programs { get; } = [];
        public List<ScalarSource> ScalarSources { get; } = [];
        public List<SubjectSource> SubjectSources { get; } = [];

        // The document-wide camera-program name table a blend or select op resolves against, the same namespace
        // WorldDefinitionValidator walks for dangling names and cycles.
        private WorldCameraProgram? ResolveProgram(string name) => WorldCameraPrograms.Find(definition: definition, name: name);
        private SdfCameraScalar Angle(BindableAngle angle, float fallback, WorldValueField field, in WorldValueSite site) {
            var scalar = angle.Value;

            if ((scalar.State is null) && (scalar.Keys is null)) {
                return Scalar(
                    fallback: fallback,
                    field: field,
                    scalar: scalar,
                    site: site
                );
            }

            var slot = ScalarSources.Count;

            ScalarSources.Add(item: new ScalarSource(
                Fallback: fallback,
                Field: field,
                IsAngle: true,
                Site: site,
                SpreadPullback: 0f,
                Value: scalar
            ));

            return SdfCameraScalar.FromSlot(
                fallback: fallback,
                slot: slot
            );
        }
        private SdfCameraScalar Scalar(BindableScalar scalar, float fallback, WorldValueField? field = null, WorldValueSite site = default) {
            if ((scalar.State is null) && (scalar.Keys is null)) {
                return SdfCameraScalar.FromLiteral(value: (((scalar.Literal is { } literal) && float.IsFinite(f: literal))
                    ? literal
                    : fallback));
            }

            var slot = ScalarSources.Count;

            ScalarSources.Add(item: new ScalarSource(
                Fallback: fallback,
                Field: field,
                Site: site,
                SpreadPullback: 0f,
                Value: scalar
            ));

            return SdfCameraScalar.FromSlot(
                fallback: fallback,
                slot: slot
            );
        }
        private SdfCameraScalar SpreadScale(float pullback) {
            if (pullback == 0f) {
                return SdfCameraScalar.FromLiteral(value: 1f);
            }

            var slot = ScalarSources.Count;

            ScalarSources.Add(item: new ScalarSource(
                Fallback: 1f,
                SpreadPullback: pullback,
                Value: null
            ));

            return SdfCameraScalar.FromSlot(
                fallback: 1f,
                slot: slot
            );
        }
        private int Subject(WorldCameraSubject? subject, in WorldValueSite site) {
            if (subject is null or WorldCameraSubject.Reference) {
                return SdfCameraProgram.ReferenceSubject;
            }

            var slot = SubjectSources.Count;

            if (subject is WorldCameraSubject.BoundPoint bound) {
                SubjectSources.Add(item: new SubjectSource(
                    Subject: subject,
                    X: AxisSlot(field: WorldValueFields.BoundPointX, scalar: bound.X, site: site),
                    Y: AxisSlot(field: WorldValueFields.BoundPointY, scalar: bound.Y, site: site),
                    Z: AxisSlot(field: WorldValueFields.BoundPointZ, scalar: bound.Z, site: site)
                ));

                return slot;
            }

            SubjectSources.Add(item: new SubjectSource(Anchor: subject.AsAnchor(), Subject: subject));

            return slot;
        }
        // A bound point's axis always takes a scalar slot, a literal one included (the mirror answers a literal as
        // itself), so Refresh reads every axis alike.
        private int AxisSlot(BindableScalar scalar, WorldValueField field, in WorldValueSite site) {
            var slot = ScalarSources.Count;

            ScalarSources.Add(item: new ScalarSource(
                Fallback: 0f,
                Field: field,
                Site: site,
                SpreadPullback: 0f,
                Value: scalar
            ));

            return slot;
        }
        // Where an operand sits in the document, which a report names and the guard's entry for the binding is keyed
        // by: the program's own place in it (the seat rig, the camera rig, or a camera's rig), so the operand is
        // addressed as the document addresses it, whatever the program is called. A program the document does not
        // declare is named by its own name.
        private WorldValueSite SiteOf(WorldCameraProgram program, int index) => new(
            Index: index,
            Section: $"{LocationOf(program: program)}.operations"
        );
        private string LocationOf(WorldCameraProgram program) {
            foreach (var (path, declared) in WorldCameraPrograms.Declared(definition: definition)) {
                if (ReferenceEquals(objA: declared, objB: program)) {
                    return path;
                }
            }

            return $"camera program '{program.Name}'";
        }
        private List<SdfCameraOp> TranslateOperations(WorldCameraProgram program) {
            var authored = program.Operations;
            var operations = new List<SdfCameraOp>(capacity: authored.Count);

            for (var index = 0; (index < authored.Count); index++) {
                switch (authored[index]) {
                    case WorldCameraProgramOp.Anchor anchor:
                        operations.Add(item: new SdfCameraOp.Anchor(SubjectSlot: Subject(site: SiteOf(index: index, program: program), subject: anchor.Subject)));

                        break;
                    case WorldCameraProgramOp.Offset offset:
                        operations.Add(item: new SdfCameraOp.Offset(
                            Scale: SpreadScale(pullback: offset.SpreadPullback),
                            Value: offset.Value.Value,
                            WorldAxes: offset.WorldAxes
                        ));

                        break;
                    case WorldCameraProgramOp.FirstPerson firstPerson:
                        operations.Add(item: new SdfCameraOp.FirstPerson(firstPerson.EyePoint.Value,
                            Scalar(fallback: 0f, field: WorldValueFields.FirstPersonActive, scalar: firstPerson.Active,
                                site: SiteOf(index: index, program: program)), firstPerson.TransitionSeconds, firstPerson.HideRadius));
                        break;
                    case WorldCameraProgramOp.LookAt lookAt:
                        operations.Add(item: new SdfCameraOp.LookAt(
                            AppliesLook: interactive,
                            FocusDistance: SdfCameraScalar.FromLiteral(value: lookAt.FocusDistance),
                            SubjectSlot: ((lookAt.Subject is { } lookSubject)
                            ? Subject(site: SiteOf(index: index, program: program), subject: lookSubject)
                            : SdfCameraProgram.FacingSubject),
                            TargetOffset: (lookAt.TargetOffset?.Value ?? Vector3.Zero),
                            WorldAxes: lookAt.WorldAxes
                        ));

                        break;
                    case WorldCameraProgramOp.Clearance clearance:
                        var site = SiteOf(index: index, program: program);

                        operations.Add(item: new SdfCameraOp.Clearance(
                            Cutaway: Scalar(fallback: 0f, field: WorldValueFields.ClearanceCutaway, scalar: clearance.Cutaway, site: site),
                            EyeRadius: Scalar(fallback: 0f, field: WorldValueFields.ClearanceEyeRadius, scalar: clearance.EyeRadius, site: site),
                            SurfaceSkin: Scalar(fallback: 0f, field: WorldValueFields.ClearanceSurfaceSkin, scalar: clearance.SurfaceSkin, site: site),
                            MaxRise: Scalar(fallback: 0f, field: WorldValueFields.ClearanceMaxRise, scalar: clearance.MaxRise, site: site),
                            MinimumBoom: Scalar(fallback: 0f, field: WorldValueFields.ClearanceMinimumBoom, scalar: clearance.MinimumBoom, site: site),
                            FadeStart: Scalar(fallback: 0f, field: WorldValueFields.ClearanceFadeStart, scalar: clearance.FadeStart, site: site),
                            FadeEnd: Scalar(fallback: 0f, field: WorldValueFields.ClearanceFadeEnd, scalar: clearance.FadeEnd, site: site),
                            CloseTargetOffset: clearance.CloseTargetOffset?.Value,
                            CloseTargetStartFraction: Scalar(fallback: 0f, field: WorldValueFields.ClearanceCloseTargetStart, scalar: clearance.CloseTargetStartFraction, site: site),
                            CloseTargetFullFraction: Scalar(fallback: 0f, field: WorldValueFields.ClearanceCloseTargetFull, scalar: clearance.CloseTargetFullFraction, site: site),
                            NearMargin: Scalar(fallback: 0f, field: WorldValueFields.ClearanceNearMargin, scalar: clearance.NearMargin, site: site),
                            RetractionSkin: Scalar(fallback: 0f, field: WorldValueFields.ClearanceRetractionSkin, scalar: clearance.RetractionSkin, site: site),
                            ObstructedTargetSkin: Scalar(fallback: 0f, field: WorldValueFields.ClearanceObstructedTargetSkin, scalar: clearance.ObstructedTargetSkin, site: site)
                        ));

                        break;
                    case WorldCameraProgramOp.Cut cut:
                        var cutSite = SiteOf(index: index, program: program);

                        operations.Add(item: new SdfCameraOp.Cut(
                            Hold: Scalar(fallback: 0f, field: WorldValueFields.CutHold, scalar: cut.Hold, site: cutSite),
                            LeadFieldOfView: ((cut.LeadFieldOfView is { } lead)
                                ? Scalar(fallback: 0f, field: WorldValueFields.CutLeadFieldOfView, scalar: lead, site: cutSite)
                                : SdfCameraScalar.FromLiteral(value: 0f)),
                            Radius: Scalar(fallback: 0f, field: WorldValueFields.CutRadius, scalar: cut.Radius, site: cutSite),
                            Spread: Scalar(fallback: 0f, field: WorldValueFields.CutSpread, scalar: cut.Spread, site: cutSite),
                            Reach: Scalar(fallback: 0f, field: WorldValueFields.CutReach, scalar: cut.Reach, site: cutSite),
                            Skin: Scalar(fallback: 0f, field: WorldValueFields.CutSkin, scalar: cut.Skin, site: cutSite),
                            Surface: Scalar(fallback: 0f, field: WorldValueFields.CutSurface, scalar: cut.Surface, site: cutSite)
                        ));

                        break;
                    case WorldCameraProgramOp.Orbit orbit:
                        operations.Add(item: new SdfCameraOp.Orbit(
                            AppliesLook: (interactive && (orbit.Look ?? true)),
                            Distance: SdfCameraScalar.FromLiteral(value: orbit.Distance),
                            Pitch: Angle(
                                angle: orbit.Pitch,
                                fallback: 0f,
                                field: WorldValueFields.OrbitPitch,
                                site: SiteOf(
                                    index: index,
                                    program: program
                                )
                            ),
                            PivotOffset: (orbit.PivotOffset?.Value ?? Vector3.Zero),
                            Yaw: Angle(
                                angle: orbit.Yaw,
                                fallback: 0f,
                                field: WorldValueFields.OrbitYaw,
                                site: SiteOf(
                                    index: index,
                                    program: program
                                )
                            )
                        ));

                        break;
                    case WorldCameraProgramOp.Path pathOp:
                        // A row a mid-mutation document no longer declares emits no op, the same rule Dynamics/Blend
                        // follow below — the validator refuses a dangling row at author time, so this can only
                        // transiently miss during a live document swap.
                        if (WorldDefinitionRows.FindCurve(
                            curves: definition.Curves,
                            name: pathOp.Curve
                        ) is { } curveRow) {
                            operations.Add(item: new SdfCameraOp.Path(
                                Curve: curveRow.Compiled,
                                Fraction: Scalar(
                                    fallback: 0f,
                                    field: WorldValueFields.PathFraction,
                                    scalar: pathOp.Fraction,
                                    site: SiteOf(
                                        index: index,
                                        program: program
                                    )
                                )
                            ));
                        }

                        break;
                    case WorldCameraProgramOp.Dynamics dynamicsOp:
                        // A row a mid-mutation document no longer declares emits no op, the same rule Blend's
                        // dangling-name case follows below — the validator refuses a dangling row at author time, so
                        // this can only transiently miss during a live document swap.
                        if (StateRows.FindDynamics(
                            dynamics: definition.Dynamics,
                            name: dynamicsOp.Row
                        ) is { } row) {
                            var parameters = row.Parameters;

                            operations.Add(item: new SdfCameraOp.Dynamics(Value: new SdfCameraDynamics(
                                Damping: parameters.Damping,
                                Frequency: parameters.Frequency,
                                Response: parameters.Response
                            )));
                        }

                        break;
                    case WorldCameraProgramOp.ClampPitch clampPitch:
                        operations.Add(item: new SdfCameraOp.ClampPitch(
                            MaxPitch: SdfCameraScalar.FromLiteral(value: clampPitch.MaxPitch),
                            MinPitch: SdfCameraScalar.FromLiteral(value: clampPitch.MinPitch)
                        ));

                        break;
                    case WorldCameraProgramOp.FieldOfView fov:
                        operations.Add(item: new SdfCameraOp.Fov(FieldOfViewRadians: Scalar(
                            fallback: OrbitRig.DefaultFieldOfViewRadians,
                            field: WorldValueFields.FieldOfView,
                            scalar: fov.FieldOfViewRadians,
                            site: SiteOf(
                                index: index,
                                program: program
                            )
                        )));

                        break;
                    case WorldCameraProgramOp.Blend blend:
                        // A name the live document no longer declares emits no op: the validator refuses a dangling
                        // blend at author time, so this can only be a mid-mutation document, and rendering the
                        // program's own framing beats blending against a pose nothing authored.
                        if (
                            (ResolveProgram(name: blend.A) is { } programA) &&
                            (ResolveProgram(name: blend.B) is { } programB)
                        ) {
                            operations.Add(item: new SdfCameraOp.Blend(
                                ProgramA: Translate(program: programA),
                                ProgramB: Translate(program: programB),
                                Weight: Scalar(
                                    fallback: 0f,
                                    field: WorldValueFields.BlendWeight,
                                    scalar: blend.Weight,
                                    site: SiteOf(
                                        index: index,
                                        program: program
                                    )
                                )
                            ));
                        }

                        break;
                    case WorldCameraProgramOp.SelectProgram selectOp:
                        // Same conservative rule as Blend: a document a live mutation left mid-transition can only
                        // transiently miss a resolved name (the validator refuses one dangling at author time), and
                        // dropping the whole op there beats resolving into a pose nothing authored.
                        if (ResolveProgram(name: selectOp.Default) is not { } defaultProgram) {
                            break;
                        }

                        var cases = new List<SdfCameraSelectCase>(capacity: selectOp.Cases.Count);
                        var everyCaseResolved = true;

                        foreach (var candidate in selectOp.Cases) {
                            if (ResolveProgram(name: candidate.Program) is not { } caseProgram) {
                                everyCaseResolved = false;

                                break;
                            }

                            cases.Add(item: new SdfCameraSelectCase(
                                Program: Translate(program: caseProgram),
                                Value: candidate.Value
                            ));
                        }

                        if (!everyCaseResolved) {
                            break;
                        }

                        operations.Add(item: new SdfCameraOp.Select(
                            Cases: cases,
                            DefaultProgram: Translate(program: defaultProgram),
                            Key: Scalar(
                                fallback: 0f,
                                field: WorldValueFields.SelectKey,
                                scalar: selectOp.Key,
                                site: SiteOf(
                                    index: index,
                                    program: program
                                )
                            )
                        ));

                        break;
                }
            }

            return operations;
        }

        public int Translate(WorldCameraProgram program) {
            var name = (program.Name ?? string.Empty);

            if (m_indexByName.TryGetValue(
                key: name,
                value: out var existing
            )) {
                return existing;
            }

            var index = Programs.Count;

            m_indexByName[name] = index;
            // Reserve the slot BEFORE walking, so a blend reaching back into this program resolves to it.
            Programs.Add(item: new SdfCameraProgram(
                Name: name,
                Operations: []
            ));
            Programs[index] = new SdfCameraProgram(
                Name: name,
                Operations: TranslateOperations(program: program)
            );

            return index;
        }
    }
    private sealed class CompiledRig : IWorldCameraProgramRig {
        private readonly WorldValueDomainGuard m_domains;
        private readonly WorldStateMirror m_mirror;
        private readonly SdfCameraProgramRig m_rig;
        private readonly IReadOnlyList<ScalarSource> m_scalarSources;
        private readonly IReadOnlyList<SubjectSource> m_subjectSources;
        // Whether each anchored subject slot has resolved a pose yet: until it has, an unresolved frame stands it at the
        // program's reference, and after, at the pose it last resolved.
        private readonly bool[] m_subjectHeld;

        public CompiledRig(SdfCameraProgramSet set, WorldStateMirror mirror, IReadOnlyList<ScalarSource> scalarSources, IReadOnlyList<SubjectSource> subjectSources, WorldValueDomainGuard domains, WorldAnchorResolver anchors) {
            Anchors = anchors;
            m_subjectHeld = new bool[subjectSources.Count];
            m_domains = domains;
            m_mirror = mirror;
            m_rig = new SdfCameraProgramRig(
                programs: set,
                scalarCount: scalarSources.Count,
                subjectCount: subjectSources.Count
            );
            m_scalarSources = scalarSources;
            m_subjectSources = subjectSources;
        }

        public SdfCameraDynamics Dynamics => m_rig.Dynamics;
        public SdfCameraLook Look {
            get => m_rig.Look;
            set => m_rig.Look = value;
        }
        public float Spread { get; set; }
        public WorldStateLease? Reads { get; set; }
        public WorldAnchorResolver Anchors { get; set; }
        public SdfCameraClearance? Clearance => m_rig.Clearance;
        public SdfCameraFirstPerson? FirstPerson => m_rig.FirstPerson;
        public SdfCameraCut? Cut => m_rig.Cut;

        // One bound operand's presented value: a binding keyed $body through the framed body's reads, anything else
        // through the mirror, an angle's keys along the shorter arc.
        private float Read(in ScalarSource source, in BindableScalar value) {
            if ((value.State is { Key: StateBinding.BodyKey }) && (Reads is { } reads)) {
                return reads.Scalar(fallback: source.Fallback, scalar: in value);
            }

            return (source.IsAngle
                ? m_mirror.Angle(angle: new BindableAngle(value: value), fallback: source.Fallback)
                : m_mirror.Scalar(fallback: source.Fallback, scalar: in value));
        }
        // Refills the evaluator's per-frame slots: a bound operand presents its state mirror slot, which the mirror
        // read at the delivered tick and engine tick and the frame interpolated, and a keyed one its keys at their
        // clock's presented phase; a subject naming a drawn thing resolves through Anchors where the caller's frame draws
        // it. Runs inside Resolve so no caller can evaluate against a stale binding by forgetting an ordering step.
        private void Refresh(in SdfAnchor reference) {
            var scalars = m_rig.Scalars;

            for (var index = 0; (index < m_scalarSources.Count); index++) {
                var source = m_scalarSources[index];

                scalars[index] = ((source.Value is { } value)
                    ? ((source.Field is { } field)
                        ? m_domains.Resolve(
                            fallback: source.Fallback,
                            field: field,
                            mirror: m_mirror,
                            scalar: in value,
                            site: source.Site,
                            value: Read(source: in source, value: in value)
                        )
                        : Read(source: in source, value: in value))
                    : (1f + (source.SpreadPullback * MathF.Max(
                        x: Spread,
                        y: 0f
                    )))
                );
            }

            var subjects = m_rig.Subjects;

            for (var index = 0; (index < m_subjectSources.Count); index++) {
                // A thing not drawn this frame (a carrier gone, a stamp not yet packed) holds where it was last framed.
                if (m_subjectSources[index].Anchor is { } anchored) {
                    if (Anchors(anchor: anchored, pose: out var drawn)) {
                        subjects[index] = drawn;
                        m_subjectHeld[index] = true;
                    } else if (!m_subjectHeld[index]) {
                        subjects[index] = reference;
                    }

                    continue;
                }

                subjects[index] = (m_subjectSources[index].Subject switch {
                    WorldCameraSubject.WorldPoint worldPoint => new SdfAnchor(
                    Orientation: Quaternion.Identity,
                    Position: worldPoint.Point.Value
                ),
                    WorldCameraSubject.BoundPoint => new SdfAnchor(
                    Orientation: Quaternion.Identity,
                    Position: new Vector3(
                        x: scalars[m_subjectSources[index].X],
                        y: scalars[m_subjectSources[index].Y],
                        z: scalars[m_subjectSources[index].Z]
                    )
                ),
                    _ => default,
                });
            }
        }

        public (Vector3 Eye, Vector3 Target, float FovRadians) Resolve(in SdfAnchor anchor, in SdfCameraClock clock) {
            Refresh(reference: in anchor);

            return m_rig.Resolve(
                anchor: in anchor,
                clock: in clock
            );
        }
    }
}
