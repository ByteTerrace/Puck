using System.Numerics;
using Puck.Commands;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.World;

public static partial class WorldDefinitionValidator {
    private static void ValidateScreens(WorldValidationRun run, IReadOnlyList<int>? rows) {
        var definition = run.Definition;
        var errors = run.Errors;
        var deferredSink = run.Deferred;
        var scope = DeclaredScreenScope(definition, run.Machines);
        var allChannelNames = DeclaredNames(rows: definition.Channels, name: static channel => channel.Name);
        // A named kit assigns meaning through its authored map, which may be empty.
        var padKits = new Dictionary<string, IReadOnlyDictionary<string, WorldPadElement>>(comparer: StringComparer.Ordinal);

        foreach (var padKit in definition.Kits) {
            if (padKit is { Name: { Length: > 0 } padKitName }) {
                _ = padKits.TryAdd(
                    key: padKitName,
                    value: padKit.Pad
                );
            }
        }

        var screens = definition.Screens;
        foreach (var index in RowOrdinals(screens.Count, rows)) {
            var screen = screens[index];
            var path = $"screens[{index}]";

            if (screen is null) {
                errors.Add(item: $"{path} is required.");
                continue;
            }

            if (screen.Parent is { } parent && WorldDefinitionRows.FindPlacement(definition.Placements, parent) is null) {
                errors.Add($"{path}.parent names unknown placement '{parent}'.");
            }

            if (
                (screen.Index < 0) ||
                (screen.Index >= SdfProgramBuilder.MaxScreenIdentities)
            ) {
                errors.Add(item: $"{path}.index {screen.Index} is outside 0..{(SdfProgramBuilder.MaxScreenIdentities - 1)}.");
            }

            if (
                (screen.Origin is null) || (screen.Right is null) || (screen.Up is null) ||
                !VectorFunctions.IsFinite(vector: screen.Origin) ||
                !VectorFunctions.IsFinite(vector: screen.Right) ||
                !VectorFunctions.IsFinite(vector: screen.Up)
            ) {
                errors.Add(item: $"{path} frame vectors must contain finite coordinates.");
            } else if (
                (screen.Right.LengthSquared() <= MinimumBasisLengthSquared) ||
                (screen.Up.LengthSquared() <= MinimumBasisLengthSquared) ||
                (Vector3.Cross(
                vector1: screen.Right,
                vector2: screen.Up
            ).LengthSquared() <= MinimumBasisLengthSquared)
            ) {
                errors.Add(item: $"{path} right/up vectors must be non-zero and linearly independent.");
            } else if (ScreenBasisSkew(screen: screen) > MaximumScreenBasisSkew) {
                errors.Add(item: $"{path} right/up vectors must be orthogonal (the unit axes' dot product is {ScreenBasisSkew(screen: screen)}, and at most {MaximumScreenBasisSkew} is accepted). They are the slab's local +X/+Y: the render path derives the slab's orientation and sampled UV from them while the collider projects its half-extents onto them, so a skewed pair renders and collides as different solids.");
            }

            if (
                !float.IsFinite(f: screen.HalfWidth) ||
                !float.IsFinite(f: screen.HalfHeight) ||
                !float.IsFinite(f: screen.HalfDepth) ||
                (screen.HalfWidth <= 0f) ||
                (screen.HalfHeight <= 0f) ||
                (screen.HalfDepth <= 0f)
            ) {
                errors.Add(item: $"{path} half extents must be finite and positive.");
            }
            if (!Enum.IsDefined(value: screen.Filter)) {
                errors.Add(item: $"{path}.filter {((uint)screen.Filter)} is not a sampler filter; a screen samples its source Nearest or Linear.");
            }
            ValidateScreenMaterialName(
                definition: definition,
                errors: errors,
                material: screen.Material,
                path: $"{path}.material",
                source: screen.Source
            );
            if ((screen.Luminance is { } luminance) && (!float.IsFinite(f: luminance) || (luminance <= 0f) || (luminance > SdfScreenEmission.MaxLuminance))) {
                errors.Add(item: $"{path}.luminance {luminance} is not a display's peak luminance; a screen shows a white picture at a luminance in (0, {SdfScreenEmission.MaxLuminance}] nits.");
            }
            if ((screen.Adaptation is { } adaptation) && (!float.IsFinite(f: adaptation) || (adaptation < 0f) || (adaptation > 1f))) {
                errors.Add(item: $"{path}.adaptation {adaptation} is not a share of the eye's adaptation; a display follows a share in [0, 1].");
            }

            // The declared source and each magazine entry cross the same source gate (a magazine entry could
            // otherwise name an undeclared camera).
            ValidateScreenSource(
                definition: definition,
                source: screen.Source,
                path: $"{path}.source",
                scope: scope,
                cablePermitted: true,
                errors: errors,
                deferred: deferredSink
            );

            ValidateRoute(
                route: screen.Route,
                source: screen.Source,
                path: $"{path}.route",
                channelNames: allChannelNames,
                padKits: padKits,
                errors: errors
            );
            if (screen.Route.Frames is { } frames) {
                var seen = new HashSet<WorldScreenEngagementFrame>();
                foreach (var frame in frames) {
                    if (!Enum.IsDefined(frame) || !seen.Add(frame) || (frame == WorldScreenEngagementFrame.Held && screen.Carry?.Camera is null)) {
                        errors.Add(item: $"{path}.route.frames contains an invalid, duplicate, or unavailable view '{frame}'.");
                    }
                }
            }
            ValidateMagazine(
                definition: definition,
                magazine: screen.Magazine,
                path: $"{path}.magazine",
                scope: scope,
                errors: errors,
                deferred: deferredSink
            );
            if (screen.Carry is { } carry) {
                ValidateCarry(
                    carry: carry,
                    definition: definition,
                    errors: errors,
                    path: $"{path}.carry"
                );
            }

            // The screen's solidity facet — a box collider from the slab's frame + margin. The effective
            // per-axis extent must stay positive (a margin that inverts the box is rejected by name).
            if (screen.Solid is { } screenSolid) {
                RequireFinite(
                    value: screenSolid.Margin,
                    name: new Subject(Member: ".solid.margin", Path: path),
                    errors: errors
                );
                // A screen's slab joins the static colliders, which hold no row a body's passes could leave out.
                if (screenSolid.Gated) {
                    errors.Add(item: $"{path}.solid: a screen's slab collides with every body from every side; a placement's solid row carries passes and a side.");
                }
                RequirePositiveEffectiveExtent(
                    halfExtents: new Vector3(
                        x: screen.HalfWidth,
                        y: screen.HalfHeight,
                        z: screen.HalfDepth
                    ),
                    margin: screenSolid.Margin,
                    path: $"{path}.solid.margin",
                    errors: errors
                );
            }
        }
    }

    // The per-axis effective-extent check for a box solidity facet: a margin that inverts any axis (halfExtent + margin
    // <= 0) is rejected by name, not turned into a negative-extent collider.
    private static void RequirePositiveEffectiveExtent(Vector3 halfExtents, float margin, string path, List<string> errors) {
        if (!float.IsFinite(f: margin)) {
            return;
        }

        if (
            ((halfExtents.X + margin) <= 0f) ||
            ((halfExtents.Y + margin) <= 0f) ||
            ((halfExtents.Z + margin) <= 0f)
        ) {
            errors.Add(item: $"{path} {margin} inverts the collider (halfExtent + margin must be > 0 on every axis).");
        }
    }
    // A non-empty kebab-case token: lowercase ASCII letters/digits, single hyphens between them, no leading/trailing
    // hyphen. The channel/link-name grammar.
    private static bool IsKebabCase(string value) {
        if (
            string.IsNullOrEmpty(value: value) ||
            (value[index: 0] == '-') ||
            (value[index: (value.Length - 1)] == '-')
        ) {
            return false;
        }

        var previousHyphen = false;

        foreach (var character in value) {
            var isLower = ((character >= 'a') && (character <= 'z'));
            var isDigit = ((character >= '0') && (character <= '9'));

            if (character == '-') {
                if (previousHyphen) {
                    return false;
                }

                previousHyphen = true;
            } else if (
                isLower ||
                isDigit
            ) {
                previousHyphen = false;
            } else {
                return false;
            }
        }

        return true;
    }
    // A world-event channel name, when present: non-empty kebab-case (lowercase, digits, single hyphens).
    private static void ValidateChannel(string? channel, string name, List<string> errors) {
        if (
            (channel is not null) &&
            !IsKebabCase(value: channel)
        ) {
            errors.Add(item: $"{name} '{channel}' must be non-empty kebab-case.");
        }
    }
    // The per-screen magazine: at least one entry, a selected index in range, and each entry crossing the SAME source
    // gate as a declared source.
    private static void ValidateMagazine(WorldDefinition definition, WorldScreenMagazine? magazine, string path, ValidationScope scope, List<string> errors, ICollection<string>? deferred) {
        if (magazine is not { } value) {
            return;
        }

        if (
            (value.Entries is null) ||
            (value.Entries.Count == 0)
        ) {
            errors.Add(item: $"{path}.entries requires at least one entry.");

            return;
        }

        if (
            (value.Selected < 0) ||
            (value.Selected >= value.Entries.Count)
        ) {
            errors.Add(item: $"{path}.selected {value.Selected} is outside 0..{(value.Entries.Count - 1)}.");
        }

        for (var index = 0; (index < value.Entries.Count); index++) {
            ValidateScreenSource(
                definition: definition,
                source: value.Entries[index],
                path: $"{path}.entries[{index}]",
                scope: scope,
                cablePermitted: false,
                errors: errors,
                deferred: deferred
            );
        }
    }
    // The references section: null names nothing. Each row's Name already crossed SafeName at JSON parse, so
    // this pass owns only uniqueness within the section and a non-empty Document — no boot-time file-existence
    // check (resolving a reference's Document is a future consumer's job). Returns the validated name set so a
    // later pass (a placement face's portal facet) can refuse an undeclared destination by name.

    // Whether a program's own ops name its reference as a subject: an anchor op on it, or a lookAt aimed at it.
    private static bool NamesReference(WorldCameraProgram program) {
        foreach (var operation in (program?.Operations ?? [])) {
            if (operation is WorldCameraProgramOp.Anchor { Subject: WorldCameraSubject.Reference } or WorldCameraProgramOp.LookAt { Subject: WorldCameraSubject.Reference }) {
                return true;
            }
        }

        return false;
    }
    // Whether a screen's carry names the camera, whose program then runs against the carried picture's face.
    private static bool CarriesCamera(WorldDefinition definition, string camera) {
        foreach (var screen in definition.Screens) {
            if (string.Equals(a: screen?.Carry?.Camera, b: camera, comparisonType: StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }
    // One authored camera subject: a subject naming a drawn thing is checked as the anchor it resolves through
    // (WorldCameraSubject.AsAnchor), a world point must be finite; a reference needs no check of its own (it names the
    // program's externally supplied reference pose, which the camera rows check).
    private static void ValidateSubject(WorldCameraSubject? subject, WorldDefinition definition, string path, ISet<string> placementIds, List<string> errors) {
        if (subject?.AsAnchor() is { } anchor) {
            ValidateAnchor(
                anchor: anchor,
                creations: definition.Creations,
                errors: errors,
                path: path,
                placementIds: placementIds,
                placements: definition.Placements,
                populationCapacity: definition.Population.Capacity
            );

            return;
        }

        switch (subject) {
            case null:
            case WorldCameraSubject.Reference:
                break;
            case WorldCameraSubject.WorldPoint worldPoint:
                if (!VectorFunctions.IsFinite(vector: worldPoint.Point)) {
                    errors.Add(item: $"{path}.point must contain finite coordinates.");
                }

                break;
            case WorldCameraSubject.BoundPoint bound:
                foreach (var (field, scalar) in (ReadOnlySpan<(WorldValueField, BindableScalar)>)[(WorldValueFields.BoundPointX, bound.X), (WorldValueFields.BoundPointY, bound.Y), (WorldValueFields.BoundPointZ, bound.Z)]) {
                    JudgeScalar(definition: definition, errors: errors, field: field, path: $"{path}.{field.Name}", scalar: scalar);
                }

                break;
            default:
                errors.Add(item: $"{path} is an unknown camera subject kind.");

                break;
        }
    }
    // A clearance op: every parameter a literal or binding in its field's domain, the literal bands ordered, and a close
    // target placed by a lookAt that aims at a subject before it.
    private static void ValidateClearance(WorldCameraProgramOp.Clearance clearance, bool aimed, WorldDefinition definition, string path, List<string> errors) {
        foreach (var (field, scalar) in (ReadOnlySpan<(WorldValueField, BindableScalar)>)[
            (WorldValueFields.ClearanceCutaway, clearance.Cutaway),
            (WorldValueFields.ClearanceEyeRadius, clearance.EyeRadius),
            (WorldValueFields.ClearanceSurfaceSkin, clearance.SurfaceSkin),
            (WorldValueFields.ClearanceMaxRise, clearance.MaxRise),
            (WorldValueFields.ClearanceMinimumBoom, clearance.MinimumBoom),
            (WorldValueFields.ClearanceFadeStart, clearance.FadeStart),
            (WorldValueFields.ClearanceFadeEnd, clearance.FadeEnd),
            (WorldValueFields.ClearanceCloseTargetStart, clearance.CloseTargetStartFraction),
            (WorldValueFields.ClearanceCloseTargetFull, clearance.CloseTargetFullFraction),
            (WorldValueFields.ClearanceNearMargin, clearance.NearMargin),
            (WorldValueFields.ClearanceRetractionSkin, clearance.RetractionSkin),
            (WorldValueFields.ClearanceObstructedTargetSkin, clearance.ObstructedTargetSkin),
        ]) {
            JudgeScalar(definition: definition, errors: errors, field: field, path: $"{path}.{field.Name}", scalar: scalar);
        }

        if ((clearance.CloseTargetFullFraction.Literal is { } full) && (clearance.CloseTargetStartFraction.Literal is { } start) && (full >= start)) {
            errors.Add(item: $"{path}.closeTargetFullFraction must be less than closeTargetStartFraction.");
        }

        if ((clearance.FadeEnd.Literal is { } fadeEnd) && (clearance.FadeStart.Literal is { } fadeStart) && (fadeEnd > fadeStart)) {
            errors.Add(item: $"{path}.fadeEnd must not exceed fadeStart.");
        }

        if (clearance.CloseTargetOffset is { } closeTarget) {
            if (!VectorFunctions.IsFinite(vector: closeTarget)) {
                errors.Add(item: $"{path}.closeTargetOffset must contain finite coordinates.");
            }

            if (!aimed) {
                errors.Add(item: $"{path}.closeTargetOffset needs a 'lookAt' op naming a subject before it, whose target offset it is measured against.");
            }
        }
    }
    // An authored camera program: name/version/operation-count, per-op finiteness and subject references, and the
    // op-ordering rules an evaluator relies on (an anchor op — if any — leads, and a clampPitch op — if any —
    // precedes the orbit op it governs). Blend's cross-program name/cycle check runs once over the whole document's
    // program table (ValidateCameraPrograms), not here — no single program's own validation can see its siblings.
    private static void ValidateProgram(WorldCameraProgram program, WorldDefinition definition, string path, ISet<string> placementIds, ISet<string> dynamicsNames, ISet<string> curveNames, List<string> errors) {
        if (program is null) {
            errors.Add(item: $"{path} is required.");

            return;
        }
        ValidateBloom(program.Bloom, (path + ".bloom"), errors);
        if (program.Trail is { } trail) {
            if (!float.IsFinite(f: trail.Strength) || (trail.Strength < 0f) || (trail.Strength > 1f)) {
                errors.Add(item: $"{path}.trail.strength is a share of a colour, from 0 to 1; got {trail.Strength}.");
            }
            if (!float.IsFinite(f: trail.HalfLife) || (trail.HalfLife <= 0f)) {
                errors.Add(item: $"{path}.trail.halfLife is a positive number of seconds; got {trail.HalfLife}.");
            }
        }

        if (string.IsNullOrWhiteSpace(value: program.Name)) {
            errors.Add(item: $"{path}.name is required.");
        }

        if (!string.Equals(
            a: program.Version,
            b: WorldCameraProgram.CurrentVersion,
            comparisonType: StringComparison.Ordinal
        )) {
            errors.Add(item: $"{path}.version '{program.Version}' must be '{WorldCameraProgram.CurrentVersion}'.");
        }

        var operations = program.Operations;

        if (
            (operations is null) ||
            (operations.Count == 0) ||
            (operations.Count > WorldCameraProgram.MaxOperations)
        ) {
            errors.Add(item: $"{path}.operations count must be within 1..{WorldCameraProgram.MaxOperations}.");

            return;
        }

        var seenAnchor = false;
        var seenClampPitch = false;
        var seenFov = false;
        var seenOrbit = false;
        var seenPath = false;
        var seenDynamics = false;
        var seenBlend = false;
        var seenSelect = false;
        var seenFirstPerson = false;
        var seenClearance = false;
        var seenCut = false;
        var seenFitGroup = false;
        var aimedAtSubject = false;

        for (var index = 0; (index < operations.Count); index++) {
            var opPath = $"{path}.operations[{index}]";

            switch (operations[index]) {
                case null:
                    errors.Add(item: $"{opPath} is required.");

                    break;
                case WorldCameraProgramOp.Anchor anchorOp:
                    if (seenAnchor) {
                        errors.Add(item: $"{opPath} is a second 'anchor' op — at most one is admitted.");
                    } else if (index != 0) {
                        errors.Add(item: $"{opPath} 'anchor' must be the first operation.");
                    }

                    seenAnchor = true;

                    ValidateSubject(
                        definition: definition,
                        errors: errors,
                        path: $"{opPath}.subject",
                        placementIds: placementIds,
                        subject: anchorOp.Subject
                    );

                    break;
                case WorldCameraProgramOp.Offset offset:
                    if (!VectorFunctions.IsFinite(vector: offset.Value)) {
                        errors.Add(item: $"{opPath}.value must contain finite coordinates.");
                    }

                    break;
                case WorldCameraProgramOp.FitGroup fitGroup:
                    if (seenFitGroup) {
                        errors.Add(item: $"{opPath} is a second 'fitGroup' op — at most one is admitted.");
                    }

                    seenFitGroup = true;
                    RequireNonNegative(value: fitGroup.Margin, name: new Subject(Member: ".margin", Path: opPath), errors: errors);
                    RequireNonNegative(value: fitGroup.MinimumDistance, name: new Subject(Member: ".minimumDistance", Path: opPath), errors: errors);

                    if (fitGroup.MaximumDistance is { } maximumDistance) {
                        RequirePositive(value: maximumDistance, name: new Subject(Member: ".maximumDistance", Path: opPath), errors: errors);

                        if (maximumDistance < fitGroup.MinimumDistance) {
                            errors.Add(item: $"{opPath}.maximumDistance must not be less than minimumDistance.");
                        }
                    }

                    if (fitGroup.MaximumFieldOfView is { } maximumFieldOfView) {
                        RequirePositive(value: maximumFieldOfView, name: new Subject(Member: ".maximumFieldOfView", Path: opPath), errors: errors);

                        if (maximumFieldOfView >= MathF.PI) {
                            errors.Add(item: $"{opPath}.maximumFieldOfView must be below pi radians.");
                        }
                    }

                    if (fitGroup.CloseRate is { } closeRate) {
                        RequirePositive(value: closeRate, name: new Subject(Member: ".closeRate", Path: opPath), errors: errors);
                    }

                    break;
                case WorldCameraProgramOp.FirstPerson firstPerson:
                    if (seenFirstPerson) {
                        errors.Add(item: $"{opPath} is a second 'firstPerson' op — at most one is admitted.");
                    }
                    seenFirstPerson = true;
                    if (!VectorFunctions.IsFinite(vector: firstPerson.EyePoint)) {
                        errors.Add(item: $"{opPath}.eyePoint must contain finite coordinates.");
                    }
                    RequireNonNegative(value: firstPerson.TransitionSeconds, name: new Subject(Member: ".transitionSeconds", Path: opPath), errors: errors);
                    RequireNonNegative(value: firstPerson.HideRadius, name: new Subject(Member: ".hideRadius", Path: opPath), errors: errors);
                    JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.FirstPersonActive,
                        path: $"{opPath}.active", scalar: firstPerson.Active);
                    break;
                case WorldCameraProgramOp.Clearance clearance:
                    if (seenClearance) {
                        errors.Add(item: $"{opPath} is a second 'clearance' op — at most one is admitted.");
                    }

                    seenClearance = true;
                    ValidateClearance(
                        aimed: aimedAtSubject,
                        clearance: clearance,
                        definition: definition,
                        errors: errors,
                        path: opPath
                    );

                    break;
                case WorldCameraProgramOp.Cut cut:
                    if (seenCut) {
                        errors.Add(item: $"{opPath} is a second 'cut' op — at most one is admitted.");
                    }

                    seenCut = true;
                    foreach (var (field, scalar) in (ReadOnlySpan<(WorldValueField, BindableScalar)>)[
                        (WorldValueFields.CutSurface, cut.Surface),
                        (WorldValueFields.CutSkin, cut.Skin),
                        (WorldValueFields.CutReach, cut.Reach),
                        (WorldValueFields.CutHold, cut.Hold),
                        (WorldValueFields.CutRadius, cut.Radius),
                        (WorldValueFields.CutSpread, cut.Spread),
                    ]) {
                        JudgeScalar(definition: definition, errors: errors, field: field, path: $"{opPath}.{field.Name}", scalar: scalar);
                    }
                    if (cut.LeadFieldOfView is { } lead) {
                        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.CutLeadFieldOfView, path: $"{opPath}.leadFieldOfView", scalar: lead);
                    }

                    break;
                case WorldCameraProgramOp.LookAt lookAt:
                    aimedAtSubject = (lookAt.Subject is not null);

                    if (lookAt.Subject is null) {
                        RequireNonNegative(
                            value: lookAt.FocusDistance,
                            name: new Subject(Member: ".focusDistance", Path: opPath),
                            errors: errors
                        );
                    } else {
                        if (
                            (lookAt.TargetOffset is { } lookAtOffset) &&
                            !VectorFunctions.IsFinite(vector: lookAtOffset)
                        ) {
                            errors.Add(item: $"{opPath}.targetOffset must contain finite coordinates.");
                        }

                        ValidateSubject(
                            definition: definition,
                            errors: errors,
                            path: $"{opPath}.subject",
                            placementIds: placementIds,
                            subject: lookAt.Subject
                        );
                    }

                    break;
                case WorldCameraProgramOp.Orbit orbit:
                    if (seenOrbit) {
                        errors.Add(item: $"{opPath} is a second 'orbit' op — at most one is admitted.");
                    }

                    seenOrbit = true;

                    RequirePositive(
                        value: orbit.Distance,
                        name: new Subject(Member: ".distance", Path: opPath),
                        errors: errors
                    );

                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.OrbitYaw,
                        path: $"{opPath}.yaw",
                        scalar: orbit.Yaw.Value
                    );
                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.OrbitPitch,
                        path: $"{opPath}.pitch",
                        scalar: orbit.Pitch.Value
                    );

                    if (
                        (orbit.PivotOffset is { } pivotOffset) &&
                        !VectorFunctions.IsFinite(vector: pivotOffset)
                    ) {
                        errors.Add(item: $"{opPath} needs a finite pivotOffset.");
                    }

                    break;
                case WorldCameraProgramOp.Path pathOp:
                    if (seenPath) {
                        errors.Add(item: $"{opPath} is a second 'path' op — at most one is admitted.");
                    } else if (index != 0) {
                        errors.Add(item: $"{opPath} 'path' must be the first operation.");
                    }

                    seenPath = true;

                    RequireDeclared(
                        declaredSet: curveNames,
                        errors: errors,
                        field: "curve",
                        path: opPath,
                        rowNoun: "curves",
                        value: pathOp.Curve
                    );
                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.PathFraction,
                        path: $"{opPath}.fraction",
                        scalar: pathOp.Fraction
                    );

                    break;
                case WorldCameraProgramOp.Dynamics dynamicsOp:
                    if (seenDynamics) {
                        errors.Add(item: $"{opPath} is a second 'dynamics' op — at most one is admitted.");
                    }

                    seenDynamics = true;

                    RequireDeclared(
                        value: dynamicsOp.Row,
                        declaredSet: dynamicsNames,
                        path: opPath,
                        field: "row",
                        rowNoun: "dynamics",
                        errors: errors
                    );

                    break;
                case WorldCameraProgramOp.ClampPitch clampPitch:
                    if (seenClampPitch) {
                        errors.Add(item: $"{opPath} is a second 'clampPitch' op — at most one is admitted.");
                    } else if (seenOrbit) {
                        errors.Add(item: $"{opPath} 'clampPitch' must precede the 'orbit' op it governs.");
                    }

                    seenClampPitch = true;

                    RequireFinite(
                        value: clampPitch.MinPitch,
                        name: new Subject(Member: ".minPitch", Path: opPath),
                        errors: errors
                    );
                    RequireFinite(
                        value: clampPitch.MaxPitch,
                        name: new Subject(Member: ".maxPitch", Path: opPath),
                        errors: errors
                    );

                    if (
                        float.IsFinite(f: clampPitch.MinPitch) &&
                        float.IsFinite(f: clampPitch.MaxPitch) &&
                        (clampPitch.MinPitch >= clampPitch.MaxPitch)
                    ) {
                        errors.Add(item: $"{opPath}.minPitch must be strictly less than maxPitch.");
                    }

                    break;
                case WorldCameraProgramOp.FieldOfView fov:
                    if (seenFov) {
                        errors.Add(item: $"{opPath} is a second 'fov' op — at most one is admitted.");
                    }

                    seenFov = true;

                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.FieldOfView,
                        path: $"{opPath}.fieldOfViewRadians",
                        scalar: fov.FieldOfViewRadians
                    );

                    break;
                case WorldCameraProgramOp.Blend blend:
                    if (seenBlend) {
                        errors.Add(item: $"{opPath} is a second 'blend' op — at most one is admitted.");
                    }

                    seenBlend = true;

                    if (
                        string.IsNullOrWhiteSpace(value: blend.A) ||
                        string.IsNullOrWhiteSpace(value: blend.B)
                    ) {
                        errors.Add(item: $"{opPath} needs non-empty program names 'a' and 'b'.");
                    }

                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.BlendWeight,
                        path: $"{opPath}.weight",
                        scalar: blend.Weight
                    );

                    break;
                case WorldCameraProgramOp.SelectProgram select:
                    if (seenSelect) {
                        errors.Add(item: $"{opPath} is a second 'select' op — at most one is admitted.");
                    }

                    seenSelect = true;

                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.SelectKey,
                        path: $"{opPath}.key",
                        scalar: select.Key
                    );

                    if (string.IsNullOrWhiteSpace(value: select.Default)) {
                        errors.Add(item: $"{opPath} needs a non-empty 'default' program name.");
                    }

                    var cases = (select.Cases ?? []);

                    if (cases.Count == 0) {
                        errors.Add(item: $"{opPath}.cases must declare at least one candidate.");
                    }

                    var caseValues = new HashSet<long>();

                    for (var caseIndex = 0; (caseIndex < cases.Count); caseIndex++) {
                        var candidate = cases[caseIndex];
                        var casePath = $"{opPath}.cases[{caseIndex}]";

                        if (candidate is null) {
                            errors.Add(item: $"{casePath} is required.");

                            continue;
                        }

                        if (string.IsNullOrWhiteSpace(value: candidate.Program)) {
                            errors.Add(item: $"{casePath} needs a non-empty program name.");
                        }

                        if (!caseValues.Add(item: candidate.Value)) {
                            errors.Add(item: $"{casePath}.value {candidate.Value} is declared more than once.");
                        }
                    }

                    break;
                default:
                    errors.Add(item: $"{opPath} is an unknown camera program op kind.");

                    break;
            }
        }

        if (
            !seenFov &&
            !seenBlend &&
            !seenSelect
        ) {
            errors.Add(item: $"{path}.operations must include a 'fov' op (or a 'blend'/'select' op resolving to programs that do) — every rig needs a rendered field of view.");
        }

        if (
            seenAnchor &&
            seenPath
        ) {
            errors.Add(item: $"{path}.operations authors both 'anchor' and 'path' — each establishes its own subject; author only one.");
        }
    }
    // views.framings: unique ids, a declared camera program each, an admissible condition and a non-negative near plane.
    private static void ValidateSeatFramings(WorldDefinition definition, IReadOnlyDictionary<string, WorldCameraProgram> programs, List<string> errors) {
        if (definition.ViewsRaw?.Framings is not { } rows) {
            return;
        }

        if (rows.Count > WorldSeatFramingCapacity.MaxRows) {
            errors.Add(item: $"views.framings declares {rows.Count} rows, exceeding the {WorldSeatFramingCapacity.MaxRows}-row ceiling.");
        }

        var ids = new HashSet<string>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < rows.Count); index++) {
            var row = rows[index];
            var path = $"views.framings[{index}]";

            if (row is null) {
                errors.Add(item: $"{path} is required.");

                continue;
            }

            RequireUniqueName(value: row.Id, seen: ids, path: path, field: "id", errors: errors);
            if (string.IsNullOrWhiteSpace(value: row.Program) || !programs.ContainsKey(key: row.Program)) {
                errors.Add(item: $"{path}.program names undeclared camera program '{row.Program}'.");
            }
            JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.SeatFramingWhen, path: $"{path}.when", scalar: row.When);
            if (!float.IsFinite(f: row.Near) || (row.Near < 0f)) {
                errors.Add(item: $"{path}.near {row.Near} must be finite and non-negative.");
            }
            if (!float.IsFinite(f: row.HideRadius) || (row.HideRadius < 0f)) {
                errors.Add(item: $"{path}.hideRadius {row.HideRadius} must be finite and non-negative.");
            }
        }
    }
    // Cross-program blend and select references: every program WorldCameraPrograms.Declared lists shares one name
    // namespace, so dangling names and cycles can only be checked once the whole table is assembled — never inside one
    // program's own validation.
    private static void ValidateCameraPrograms(IReadOnlyDictionary<string, WorldCameraProgram> programs, List<string> errors) {
        var visiting = new HashSet<string>(comparer: StringComparer.Ordinal);
        var settled = new HashSet<string>(comparer: StringComparer.Ordinal);

        void Walk(string name, string path) {
            if (
                settled.Contains(item: name) ||
                !programs.TryGetValue(
                key: name,
                value: out var program
            )
            ) {
                return;
            }

            if (!visiting.Add(item: name)) {
                errors.Add(item: $"{path} names '{name}', which cycles back to a program already being blended.");

                return;
            }

            if (program.BlendOp is { } blend) {
                if (
                    !string.IsNullOrWhiteSpace(value: blend.A) &&
                    !programs.ContainsKey(key: blend.A)
                ) {
                    errors.Add(item: $"{path} blend.a names undeclared camera program '{blend.A}'.");
                } else if (!string.IsNullOrWhiteSpace(value: blend.A)) {
                    Walk(
                        name: blend.A,
                        path: $"{path} -> '{blend.A}'"
                    );
                }

                if (
                    !string.IsNullOrWhiteSpace(value: blend.B) &&
                    !programs.ContainsKey(key: blend.B)
                ) {
                    errors.Add(item: $"{path} blend.b names undeclared camera program '{blend.B}'.");
                } else if (!string.IsNullOrWhiteSpace(value: blend.B)) {
                    Walk(
                        name: blend.B,
                        path: $"{path} -> '{blend.B}'"
                    );
                }
            }

            if (program.SelectOp is { } select) {
                if (
                    !string.IsNullOrWhiteSpace(value: select.Default) &&
                    !programs.ContainsKey(key: select.Default)
                ) {
                    errors.Add(item: $"{path} select.default names undeclared camera program '{select.Default}'.");
                } else if (!string.IsNullOrWhiteSpace(value: select.Default)) {
                    Walk(
                        name: select.Default,
                        path: $"{path} -> '{select.Default}'"
                    );
                }

                foreach (var candidate in (select.Cases ?? [])) {
                    if (candidate is not { Program: { Length: > 0 } candidateProgram }) {
                        continue;
                    }

                    if (!programs.ContainsKey(key: candidateProgram)) {
                        errors.Add(item: $"{path} select.cases names undeclared camera program '{candidateProgram}'.");

                        continue;
                    }

                    Walk(
                        name: candidateProgram,
                        path: $"{path} -> '{candidateProgram}'"
                    );
                }
            }

            _ = visiting.Remove(item: name);
            _ = settled.Add(item: name);
        }

        foreach (var name in programs.Keys) {
            Walk(
                name: name,
                path: $"cameras program '{name}'"
            );
        }
    }
    private static void ValidateRouteInteraction(WorldRouteInteraction? interaction, WorldRouteDistance? distance, string path, ISet<string> channels, List<string> errors) {
        if (interaction is { } policy) {
            CheckChannel(policy.Enter, "enter");
            CheckChannel(policy.Leave, "leave");
        }
        if (distance?.Axis is { } axis &&
            (!VectorFunctions.IsFinite(vector: axis) || Puck.Maths.FixedVector3.FromVector3(value: axis) == Puck.Maths.FixedVector3.Zero)) {
            errors.Add(item: $"{path}.distance.axis must be finite and nonzero in fixed point.");
        }

        if (distance?.HalfDepth is { } depth && (distance.Axis is null || !float.IsFinite(depth) || depth < 0f)) {
            errors.Add(item: $"{path}.distance.halfDepth requires an axis and a finite non-negative distance.");
        }

        void CheckChannel(string? channel, string member) {
            if (channel is not null && !channels.Contains(channel)) {
                errors.Add(item: $"{path}.interaction.{member} '{channel}' names no declared channel.");
            }
        }
    }

    private static void ValidateRoute(WorldScreenRoute route, WorldScreenSource? source, string path, ISet<string> channelNames, IReadOnlyDictionary<string, IReadOnlyDictionary<string, WorldPadElement>> padKits, List<string> errors) {
        RequireNonNegative(
            value: route.EngageRadius,
            name: new Subject(Member: ".engageRadius", Path: path),
            errors: errors
        );

        if (route.Regions is { } regions) {
            if (route.Input != Puck.Commands.SourceDestination.Simulation) {
                errors.Add(item: $"{path}.regions are hit-tested by a pointer read, which only a Simulation route answers.");
            }

            WorldPointerRegion.Validate(errors: errors, path: $"{path}.regions", regions: regions);
        }

        ValidateRouteInteraction(route.Interaction, route.Distance, path, channelNames, errors);
        ValidateChannel(
            channel: route.CycleChannel,
            name: $"{path}.cycleChannel",
            errors: errors
        );

        if (!route.Engageable && (route.Interaction is not null || route.CycleChannel is not null)) {
            errors.Add(item: $"{path} must be engageable to name an interaction or cycleChannel.");
        }

        if (route.Channels is { } mask) {
            if (mask.Count == 0) {
                errors.Add(item: $"{path}.channels omit the field for 'reach everything' instead of an empty list — an authored empty mask reaches nothing by accident.");
            }

            for (var index = 0; (index < mask.Count); index++) {
                if (!channelNames.Contains(item: mask[index])) {
                    errors.Add(item: $"{path}.channels[{index}] '{mask[index]}' names no declared channel.");
                }
            }
        }

        if (route.Kit is { Length: > 0 } kit) {
            if (!padKits.TryGetValue(
                key: kit,
                value: out var pad
            )) {
                errors.Add(item: $"{path}.kit '{kit}' names no declared kit.");
            } else if (
                (route.Interaction?.Leave is { Length: > 0 } leave) &&
                pad.ContainsKey(key: leave)
            ) {
                errors.Add(item: $"{path}.interaction.leave '{leave}' is a pad button of kit '{kit}'.");
            }
        }
        if (route.Input == SourceDestination.Passthrough) {
            errors.Add(item: $"{path}.input 'Passthrough' is refused: host passthrough exists only for a source the local user opened on their own machine, and a world document, whether authored locally or arrived through a portal, can never create a passthrough source or send it input.");
        } else if (
            (route.Input is { } input) &&
            !Enum.IsDefined(value: input)
        ) {
            errors.Add(item: $"{path}.input {((int)input)} is not a destination.");
        }
        // The ports' names are the provider's; the machine host checks them against the bound runtime's ports.
        if (route.Ports is { } ports) {
            if (ports.Count == 0) {
                errors.Add(item: $"{path}.ports is empty: name the machine input ports its seats drive, or omit it for a machine with a sole port.");
            } else if (!route.Engageable) {
                errors.Add(item: $"{path}.ports are named but engageable is false: a passive display drives no input port.");
            }

            var seen = new HashSet<string>(comparer: StringComparer.Ordinal);

            for (var index = 0; (index < ports.Count); index++) {
                if (string.IsNullOrWhiteSpace(value: ports[index])) {
                    errors.Add(item: $"{path}.ports[{index}] must name a machine input port.");
                } else if (!seen.Add(item: ports[index])) {
                    errors.Add(item: $"{path}.ports[{index}] '{ports[index]}' is named twice: each port seats one player.");
                }
            }
        }
        if (route.Display is { } display) {
            ValidateDisplay(
                display: display,
                engageable: route.Engageable,
                errors: errors,
                path: $"{path}.display"
            );
        }
        if (route.PadPointer is { } padPointer) {
            ValidatePadPointer(
                engageable: route.Engageable,
                errors: errors,
                padPointer: padPointer,
                path: $"{path}.padPointer",
                source: source
            );
        }
    }
    // A pad drives the pointer only over a window or desktop a seat engaged on the screen frames, so the feel belongs
    // to an engageable screen showing a capture, and each speed is a finite rate in its own range.
    private static void ValidatePadPointer(WorldScreenPadPointer padPointer, bool engageable, WorldScreenSource? source, string path, List<string> errors) {
        if (!engageable) {
            errors.Add(item: $"{path} is authored but engageable is false: only a seat engaged on the screen drives its pointer.");
        }
        if (!WorldImageProducerSettings.IsPassthroughCapture(source: source)) {
            errors.Add(item: $"{path} is authored but the screen shows no capture: a pad drives the pointer only over a window or desktop the local user opens.");
        }
        if (!(float.IsFinite(f: padPointer.Speed) && (padPointer.Speed > 0f))) {
            errors.Add(item: $"{path}.speed must be a positive number of picture heights per second.");
        }
        if (!(float.IsFinite(f: padPointer.Curve) && (padPointer.Curve >= 1f))) {
            errors.Add(item: $"{path}.curve must be at least 1.");
        }
        if (!(float.IsFinite(f: padPointer.Boost) && (padPointer.Boost >= 1f))) {
            errors.Add(item: $"{path}.boost must be at least 1.");
        }
        RequireNonNegative(
            errors: errors,
            name: new Subject(Member: ".rampSeconds", Path: path),
            value: padPointer.RampSeconds
        );
        RequireNonNegative(
            errors: errors,
            name: new Subject(Member: ".scrollSpeed", Path: path),
            value: padPointer.ScrollSpeed
        );
    }
    // A carried screen's picture rides an ungrouped box of its anchor's creation, so the anchor (a look and any pose it
    // names, or attached placements) and the box must all resolve: the presentation reads the box's face as the picture.
    private static void ValidateCarry(WorldDefinition definition, WorldScreenCarry carry, string path, List<string> errors) {
        if (
            (carry.Camera is { } camera) &&
            !definition.Cameras.Any(predicate: row => string.Equals(a: row.Name, b: camera, comparisonType: StringComparison.Ordinal))
        ) {
            errors.Add(item: $"{path}.camera '{camera}' names no cameras row.");
        }
        if (carry.Placements is { } placements) {
            ValidatePlacementCarry(definition: definition, carry: carry, placements: placements, path: path, errors: errors);

            return;
        }
        if (carry.Look is null) {
            errors.Add(item: $"{path} names neither a look nor placements: a carried picture rides one of the two.");

            return;
        }

        WorldLook? look = null;

        foreach (var row in definition.Looks) {
            if (string.Equals(a: row.Name.Value, b: carry.Look, comparisonType: StringComparison.Ordinal)) {
                look = row;

                break;
            }
        }

        if (
            (look?.Source is not WorldLookSource.Creation source) ||
            (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: source.PrototypeId.Value) is not { } creation)
        ) {
            errors.Add(item: $"{path}.look '{carry.Look}' names no creation look row.");

            return;
        }
        if ((carry.Pose is { } pose) && ((look.Motion.Poses is not { } poses) || !poses.ContainsKey(key: pose))) {
            errors.Add(item: $"{path}.pose '{carry.Pose}' is not a pose of look '{carry.Look}' (its motion.poses names the frames a body holds).");
        }

        if (CarryBoxRefusal(carry: carry, creation: creation) is { } refusal) {
            errors.Add(item: $"{path}.shape '{carry.Shape}' {refusal} of look '{carry.Look}''s creation '{source.PrototypeId.Value}'.");
        }
    }
    // A placement-carried picture rides attached rows (only a row riding a body moves with a holder), each of which can
    // show the box in at least one of the creations its responses choose; where it shows the box, the box is an ungrouped
    // box.
    private static void ValidatePlacementCarry(WorldDefinition definition, WorldScreenCarry carry, IReadOnlyList<string> placements, string path, List<string> errors) {
        if (carry.Look is not null) {
            errors.Add(item: $"{path} names both a look and placements: a carried picture rides one of the two.");
        }
        if (carry.Pose is not null) {
            errors.Add(item: $"{path}.pose is authored without a look: a pose is a look's.");
        }
        if (placements.Count == 0) {
            errors.Add(item: $"{path}.placements is empty.");
        }

        var rows = WorldPlacementIndex.Of(placements: definition.Placements).Rows;

        for (var index = 0; (index < placements.Count); index++) {
            var id = placements[index];

            if (!rows.TryGetValue(key: id, value: out var row)) {
                errors.Add(item: $"{path}.placements[{index}] '{id}' names no placement.");

                continue;
            }
            if (row.Attach is null) {
                errors.Add(item: $"{path}.placements[{index}] '{id}' rides no body (it has no attach): a carried picture moves with its holder.");
            }

            var shows = false;

            foreach (var prototypeId in WorldPlacementResponse.Showable(placement: row)) {
                if (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: prototypeId) is not { } creation) {
                    continue;
                }
                if (carry.ShapeSlotIn(shapes: creation.Document.Shapes) is null) {
                    continue;
                }

                shows = true;

                if (CarryBoxRefusal(carry: carry, creation: creation) is { } refusal) {
                    errors.Add(item: $"{path}.shape '{carry.Shape}' {refusal} of placement '{id}''s creation '{prototypeId}'.");
                }
            }
            if (!shows) {
                errors.Add(item: $"{path}.shape '{carry.Shape}' names no shape of any creation placement '{id}' shows.");
            }
        }
    }
    // Why a creation's carried box cannot show a picture, or null when it can: the box must exist and be an ungrouped box,
    // whose front face is the picture.
    private static string? CarryBoxRefusal(WorldScreenCarry carry, WorldPrototype creation) {
        if (carry.ShapeSlotIn(shapes: creation.Document.Shapes) is not { } slot) {
            return "names no shape";
        }

        var shape = creation.Document.Shapes![slot];

        return (((shape.Type != SdfSolidPrimitive.Box) || ((shape.Group ?? 0) != 0)) ? "must be an ungrouped box (its front face shows the picture), not a shape" : null);
    }
    // How an engaged seat's framed view of the screen is matted: only an engageable screen is ever seen that way, and
    // its fill is a colour.
    private static void ValidateDisplay(WorldScreenDisplay display, bool engageable, string path, List<string> errors) {
        if (!engageable) {
            errors.Add(item: $"{path} is authored but engageable is false: only a seat engaged on the screen sees its display.");
        }
        if (
            (display.Fill is { } fill) &&
            !IsHexColor(value: fill)
        ) {
            errors.Add(item: $"{path}.fill '{fill}' must be #RRGGBB.");
        }
    }

    // The one frame-source gate, shared by a screen row/magazine entry's own Producer/View/Probe arms
    // (ValidateScreenSource) and a probe socket (WorldDefinitionValidator.Probes.cs' ValidateProbeStream): a producer
    // names a registered producer whose shape accepts its settings (WorldImageProducerVocabulary); a view names a
    // declared cameras[] row; a probe names another declared probes[] row. A probe socket binding a camera source has
    // no meaningful use for its profile (a probe kernel reads the hosting camera graph's existing feed rather than
    // negotiating its own capture extent) — validated to the same shape as a screen row anyway rather than forking a
    // second, looser gate for one field nobody reads. Self-reference (a probe socket naming its own enclosing row) is the ONE rule
    // this method cannot see — the caller checks it, since only a probe socket call site knows which probe is
    // enclosing. Internal (not private): HudRowValidation.ValidateElement (HudValidation.cs) is a separate class in
    // this same assembly that reuses this exact gate for a hud.panels Frame element's own bound source — widening the
    // member rather than granting InternalsVisibleTo to another project (there is none to grant it to; both types
    // already share this assembly).
    internal static void ValidateFrameSource(WorldDefinition definition, WorldFrameSource? source, string path, HashSet<string> cameras, List<string> errors) {
        switch (source) {
            case null:
                errors.Add(item: $"{path} is required.");

                break;
            case WorldScreenSource.Producer producer:
                WorldImageProducerVocabulary.Validate(
                    definition: definition,
                    errors: errors,
                    path: path,
                    source: producer
                );

                break;
            case WorldScreenSource.View view:
                if (!cameras.Contains(item: view.CameraName)) {
                    errors.Add(item: $"{path}.view references undeclared camera '{view.CameraName}'.");
                }

                break;
            case WorldScreenSource.Probe probe:
                if (!DeclaresProbe(
                    definition: definition,
                    id: probe.Id
                )) {
                    errors.Add(item: $"{path}.probe.id '{probe.Id}' names no declared probe.");
                }

                break;
            default:
                errors.Add(item: $"{path} is an unrecognized frame source kind.");

                break;
        }
    }

    // The screen materials: unique ids, and every term in its range.
    private static void ValidateScreenMaterials(IReadOnlyList<WorldScreenMaterial> materials, List<string> errors) {
        var ids = new HashSet<string>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < materials.Count); index++) {
            var material = materials[index];
            var path = $"screenMaterials[{index}]";

            if (material is null) {
                errors.Add(item: $"{path} is required.");

                continue;
            }

            _ = RequireUniqueName(value: material.Id, seen: ids, path: path, field: "id", errors: errors);
            RequireUnitInterval(value: material.Scanlines, name: new Subject(Member: ".scanlines", Path: path), errors: errors);
            RequireUnitInterval(value: material.SubpixelStripes, name: new Subject(Member: ".subpixelStripes", Path: path), errors: errors);
            RequireUnitInterval(value: material.Vignette, name: new Subject(Member: ".vignette", Path: path), errors: errors);
            RequireUnitInterval(value: material.Glint, name: new Subject(Member: ".glint", Path: path), errors: errors);
            RequirePositive(value: material.GlintPower, name: new Subject(Member: ".glintPower", Path: path), errors: errors);
            RequireRange(value: material.CornerRadius, min: 0f, max: 0.5f, maxExclusive: true, name: new Subject(Member: ".cornerRadius", Path: path), errors: errors);
            RequireRange(value: material.EdgeSoftness, min: 0f, max: 0.5f, maxExclusive: true, name: new Subject(Member: ".edgeSoftness", Path: path), errors: errors);
        }
    }
    // A screen's or face's material names a declared screen material, and never on a window: a window is an opening onto
    // another place, not a display.
    private static void ValidateScreenMaterialName(WorldDefinition definition, string? material, WorldScreenSource? source, string path, List<string> errors) {
        if (material is null) {
            return;
        }

        if (definition.ScreenMaterialOf(id: material) is null) {
            errors.Add(item: $"{path} '{material}' names no declared screen material (screenMaterials).");
        }

        if (source is WorldScreenSource.Session { Projection: WorldScreenProjection.Window }) {
            errors.Add(item: $"{path} '{material}' is refused on a window: a window is an opening, not a display.");
        }
    }
    // The one screen-source gate, shared by a declared source and every magazine entry, so a magazine entry cannot name
    // an undeclared camera.
    private static void ValidateScreenSource(WorldDefinition definition, WorldScreenSource source, string path, ValidationScope scope, bool cablePermitted, List<string> errors, ICollection<string>? deferred) {
        var cameras = scope.Cameras;
        var destinationNames = scope.DestinationNames;
        var fontNames = scope.FontNames;
        var hasTextCatalog = scope.HasTextCatalog;

        switch (source) {
            case null:
                errors.Add(item: $"{path} is required.");

                return;
            case WorldScreenSource.Machine machine:
                if (string.IsNullOrWhiteSpace(value: machine.Instance)) {
                    errors.Add(item: $"{path}.machine.instance is required.");
                } else if (!definition.Machines.Any(predicate: candidate => ((candidate is not null) && string.Equals(
                    a: candidate.Name,
                    b: machine.Instance,
                    comparisonType: StringComparison.Ordinal
                )))) {
                    errors.Add(item: $"{path}.machine.instance '{machine.Instance}' names no declared machine.");
                }

                if (string.IsNullOrWhiteSpace(value: machine.Output)) {
                    errors.Add(item: $"{path}.machine.output is required.");
                } else if (
                    (scope.Machines is { } machines) &&
                    (definition.Machines.FirstOrDefault(predicate: candidate => ((candidate is not null) && string.Equals(
                    a: candidate.Name,
                    b: machine.Instance,
                    comparisonType: StringComparison.Ordinal
                ))) is { } declaration) &&
                    machines.TryDescriptor(
                    declaration.Engine,
                    out var descriptor
                ) &&
                    !descriptor.VideoOutputs.Any(predicate: port => string.Equals(
                    a: port.Name,
                    b: machine.Output,
                    comparisonType: StringComparison.Ordinal
                ))
                ) {
                    errors.Add(item: $"{path}.machine.output '{machine.Output}' is not declared by machine '{machine.Instance}'.");
                } else if (scope.Machines is null) {
                    deferred?.Add(item: $"{path}.machine.output: validation of output '{machine.Output}' is deferred because no machine catalog was supplied.");
                }

                return;
            case WorldFrameSource frame:
                // Producer/View/Probe — the frame-producing arms — share one gate with a probe socket's own
                // bound source (ValidateFrameSource above).
                ValidateFrameSource(
                    cameras: cameras,
                    definition: definition,
                    errors: errors,
                    path: path,
                    source: frame
                );

                return;
            case WorldScreenSource.Session session:
                // No placement face reaches here (a top-level screens row or magazine entry) — portal:null makes
                // ValidateSessionSource refuse Window unconditionally, which is correct: there is no face for a
                // portal facet to sit on, so no counterpart can ever pair with a window authored at this position.
                ValidateSessionSource(
                    destinationNames: destinationNames,
                    errors: errors,
                    path: path,
                    portal: null,
                    session: session
                );

                return;
            case WorldScreenSource.Text text:
                ValidateTextSource(
                    definition: definition,
                    errors: errors,
                    fontNames: fontNames,
                    hasTextCatalog: hasTextCatalog,
                    path: path,
                    text: text
                );

                return;
            default:
                return;
        }
    }
    private static void ValidateSeatControl(WorldSeatViewControl control, string path, List<string> errors) {
        if (control is null) {
            errors.Add(item: $"{path} is required.");
            return;
        }
        if (!Enum.IsDefined(value: control.YawReference)) {
            errors.Add(item: $"{path}.yawReference is unknown.");
        }
        if (!Enum.IsDefined(value: control.FaceFrame)) {
            errors.Add(item: $"{path}.faceFrame is unknown.");
        }
        if (!Enum.IsDefined(value: control.Jump)) {
            errors.Add(item: $"{path}.jump is unknown.");
        }
        if (control.Boom is { } boom) {
            RequirePositive(value: boom.Minimum, name: new Subject(Member: ".boom.minimum", Path: path), errors: errors);
            RequirePositive(value: boom.Maximum, name: new Subject(Member: ".boom.maximum", Path: path), errors: errors);
            RequirePositive(value: boom.Step, name: new Subject(Member: ".boom.step", Path: path), errors: errors);
            if (boom.Maximum < boom.Minimum) {
                errors.Add(item: $"{path}.boom.maximum must be at least minimum.");
            }
        }
        if (control.AutoFirstPerson is { } automatic) {
            RequirePositive(value: automatic.EntryDistance, name: new Subject(Member: ".autoFirstPerson.entryDistance", Path: path), errors: errors);
            RequirePositive(value: automatic.ExitDistance, name: new Subject(Member: ".autoFirstPerson.exitDistance", Path: path), errors: errors);
            RequirePositive(value: automatic.EntrySeconds, name: new Subject(Member: ".autoFirstPerson.entrySeconds", Path: path), errors: errors);
            RequirePositive(value: automatic.ExitSeconds, name: new Subject(Member: ".autoFirstPerson.exitSeconds", Path: path), errors: errors);
            if (automatic.ExitDistance <= automatic.EntryDistance) {
                errors.Add(item: $"{path}.autoFirstPerson.exitDistance must exceed entryDistance.");
            }
        }
        RequireRange(
            value: control.MinPitch,
            min: (-MathF.PI / 2f),
            max: (MathF.PI / 2f),
            name: $"{path}.minPitch",
            errors: errors
        );
        RequireRange(
            value: control.MaxPitch,
            min: (-MathF.PI / 2f),
            max: (MathF.PI / 2f),
            name: $"{path}.maxPitch",
            errors: errors
        );

        if (
            float.IsFinite(f: control.MinPitch) &&
            float.IsFinite(f: control.MaxPitch) &&
            (control.MinPitch >= control.MaxPitch)
        ) {
            errors.Add(item: $"{path}.minPitch must be less than {path}.maxPitch.");
        }
        if (control.Follow is { } follow) {
            RequirePositive(
                value: follow.Rate,
                name: new Subject(Member: ".follow.rate", Path: path),
                errors: errors
            );
            if (control.YawReference != WorldSeatYawReference.World) {
                errors.Add(item: $"{path}.follow needs {path}.yawReference 'World' — a body-relative yaw already rides the body.");
            }
        }
    }
    // A seat's control feel (PRESENTATION-ONLY, REQUIRED): pointer sensitivities, stick look rate, and gyro response
    // finite and non-negative. The member itself is required — an absent row is refused by the caller before this
    // runs, never silently defaulted.
    private static void ValidateSeatLook(WorldSeatCameraFeel seatLook, string path, List<string> errors) {
        RequireNonNegative(
            value: seatLook.YawSensitivity,
            name: new Subject(Member: ".yawSensitivity", Path: path),
            errors: errors
        );

        RequireNonNegative(
            value: seatLook.PitchSensitivity,
            name: new Subject(Member: ".pitchSensitivity", Path: path),
            errors: errors
        );

        RequireNonNegative(
            value: seatLook.StickLookRate,
            name: new Subject(Member: ".stickLookRate", Path: path),
            errors: errors
        );

        var gyro = seatLook.Gyro;

        RequireNonNegative(
            value: gyro.Scale,
            name: new Subject(Member: ".gyro.scale", Path: path),
            errors: errors
        );
        if (
            !VectorFunctions.IsFinite(vector: gyro.DeadZone) ||
            (gyro.DeadZone.X < 0f) ||
            (gyro.DeadZone.Y < 0f) ||
            (gyro.DeadZone.Z < 0f)
        ) {
            errors.Add(item: $"{path}.gyro.deadZone components must be finite and non-negative.");
        }
        if (!VectorFunctions.IsFinite(vector: gyro.Yaw)) {
            errors.Add(item: $"{path}.gyro.yaw components must be finite.");
        }
        if (!VectorFunctions.IsFinite(vector: gyro.Pitch)) {
            errors.Add(item: $"{path}.gyro.pitch components must be finite.");
        }
    }
    // The session-source gate, shared by a declared/magazine-entry source (which carries the current document's
    // destinationNames) and a placement face override (ValidateFaceSources, which already threads destinationNames
    // for the PORTAL facet on the same row). Destination must name a declared destinations row — the row's own
    // resolution (reference/instance/generation) is a bind-time fact this pass cannot see (see docs/architecture/worlds.md).
    // Camera, when present, is validated only as non-empty here — the destination's own definition is not joined at
    // boot, so an unknown camera name is a loud bind-time refusal (WorldScreenBinder), never a boot refusal.
    private static void ValidateSessionSource(WorldScreenSource.Session session, HashSet<string> destinationNames, WorldPlacementPortal? portal, string path, List<string> errors) {
        // A mirror observes the world the face stands in, which no row names. A session onto each traveller's origin would
        // be one image per viewer, which a face's one window cannot show: an origin door's glass is the mirror.
        var mirror = string.Equals(a: session.Destination, b: WorldFaceRoutes.SelfDestination, comparisonType: StringComparison.Ordinal);

        if (string.Equals(a: session.Destination, b: WorldFaceRoutes.OriginDestination, comparisonType: StringComparison.Ordinal)) {
            errors.Add(item: $"{path}.session.destination '{WorldFaceRoutes.OriginDestination}' names each traveller's own way back, which one window cannot show to every viewer; an origin door's glass observes '{WorldFaceRoutes.SelfDestination}', the mirror.");
        } else if (!mirror) {
            RequireDeclaredListing(
                declaredSet: destinationNames,
                errors: errors,
                rowNoun: "destinations row",
                subject: $"{path}.session.destination '{session.Destination}'",
                value: session.Destination
            );
        }

        if (
            (session.CameraName is { } camera) &&
            string.IsNullOrWhiteSpace(value: camera)
        ) {
            errors.Add(item: $"{path}.session.camera must be non-empty when present.");
        }

        if (session.Attention is { } attention) {
            // A reach is a distance; the glimpse reaches at least as far as the watch, or the bands would cross.
            if (attention.WatchedWithin is { } watched && !(float.IsFinite(f: watched) && (watched >= 0f))) {
                errors.Add(item: $"{path}.session.attention.watchedWithin {watched} must be a finite distance of at least 0.");
            }
            if (attention.GlimpsedWithin is { } glimpsed && !(float.IsFinite(f: glimpsed) && (glimpsed >= 0f))) {
                errors.Add(item: $"{path}.session.attention.glimpsedWithin {glimpsed} must be a finite distance of at least 0.");
            }
            if ((attention.GlimpsedWithin is { } far) && ((attention.WatchedWithin is not { } near) || (far < near))) {
                errors.Add(item: $"{path}.session.attention.glimpsedWithin {far} must be at least watchedWithin: a surface that watches at any distance, or farther than it glimpses, never glimpses.");
            }
        }

        // WINDOW needs the SAME face's own portal facet: the aperture (WorldFaceCatalog) and the isometry that maps
        // the viewer's eye through it both come from the SAME mapped border pair, so a face with no counterpart has
        // no destination-space frame to fit an off-axis frustum against. A top-level screens row or magazine entry
        // passes portal:null unconditionally (see the two call sites) and is refused here for the identical reason.
        if (session.Projection == WorldScreenProjection.Window) {
            // A mirror's window fits the face against itself, so its door needs no counterpart.
            if (mirror ? (portal is not { Arrival: WorldPortalArrival.Mapped }) : (portal is not { Arrival: WorldPortalArrival.Mapped, Counterpart: not null })) {
                errors.Add(item: $"{path}.session.projection 'window' requires THIS SAME face's portal facet to author arrival 'mapped' with a counterpart — a window has no destination-space aperture to fit a frustum against without a mapped border pair.");
            }

            // A window renders at the extent its glass covers on screen, so a pixel resolution would be ignored.
            if (session.Resolution is not null) {
                errors.Add(item: $"{path}.session.resolution must be absent under projection 'window': a window renders at the extent its glass covers on screen.");
            }
        }

        // A ripple refracts the opening's image, and only a window is an opening: a display's glass has its own treatment.
        if (session.Ripple is { } ripple) {
            if (session.Projection != WorldScreenProjection.Window) {
                errors.Add(item: $"{path}.session.ripple requires projection 'window': only an opening ripples.");
            }
            if (!float.IsFinite(f: ripple.IdleAmplitude) || (ripple.IdleAmplitude < 0f)) { errors.Add(item: $"{path}.session.ripple.idleAmplitude must be finite and nonnegative."); }
            if (!float.IsFinite(f: ripple.ContactAmplitude) || (ripple.ContactAmplitude < 0f)) { errors.Add(item: $"{path}.session.ripple.contactAmplitude must be finite and nonnegative."); }
            if (!float.IsFinite(f: ripple.Speed) || (ripple.Speed < 0f)) { errors.Add(item: $"{path}.session.ripple.speed must be finite and nonnegative."); }
            if (!float.IsFinite(f: ripple.RingLength) || (ripple.RingLength < 0f)) { errors.Add(item: $"{path}.session.ripple.ringLength must be finite and nonnegative."); }
            if (!float.IsFinite(f: ripple.Lifetime) || (ripple.Lifetime < 0f)) { errors.Add(item: $"{path}.session.ripple.lifetime must be finite and nonnegative."); }
            RequireRange(value: ripple.Edge, min: 0f, max: 0.5f, name: $"{path}.session.ripple.edge", errors: errors);
            if (!float.IsFinite(f: ripple.Glow) || (ripple.Glow < 0f)) { errors.Add(item: $"{path}.session.ripple.glow must be finite and nonnegative."); }
            RequireRange(value: ripple.TouchStrength, min: 0f, max: 1f, name: $"{path}.session.ripple.touchStrength", errors: errors);
            RequireRange(value: ripple.CrossStrength, min: 0f, max: 1f, name: $"{path}.session.ripple.crossStrength", errors: errors);
            if (!float.IsFinite(f: ripple.Reach) || (ripple.Reach < 0f)) { errors.Add(item: $"{path}.session.ripple.reach must be finite and nonnegative."); }
            if (ripple.GlowColor is { } color) {
                var rgb = (System.Numerics.Vector3)color;

                if (!float.IsFinite(f: rgb.X) || (rgb.X < 0f) || !float.IsFinite(f: rgb.Y) || (rgb.Y < 0f) || !float.IsFinite(f: rgb.Z) || (rgb.Z < 0f)) {
                    errors.Add(item: $"{path}.session.ripple.glowColor components must be finite and nonnegative.");
                }
            }
        }
        RequireRange(value: session.WindowAdaptation, min: 0f, max: 1f, name: $"{path}.session.windowAdaptation", errors: errors);
        if ((session.WindowAdaptation != 0f) && (session.Projection != WorldScreenProjection.Window)) {
            errors.Add(item: $"{path}.session.windowAdaptation requires projection 'window': only an opening adapts window exposure.");
        }
        // The far product stands in for what a glass shows while the glass is small on the display, which only a window's
        // glass is measured by.
        if (session.FarProductBelow is { } farBelow) {
            if (!float.IsFinite(f: farBelow) || (farBelow <= 0f)) {
                errors.Add(item: $"{path}.session.farProductBelow must be finite and positive: it is the display pixels the glass spans.");
            }
            if (session.Projection != WorldScreenProjection.Window) {
                errors.Add(item: $"{path}.session.farProductBelow requires projection 'window': only a window's glass is measured on the display.");
            }
        }

        if (
            (session.Fallback is { } fallback) &&
            !IsHexColor(value: fallback)
        ) {
            errors.Add(item: $"{path}.session.fallback '{fallback}' must be #RRGGBB.");
        }

        if (session.Resolution is { } resolution) {
            if (
                (resolution.Width <= 0) ||
                (resolution.Height <= 0) ||
                (resolution.Width > MaxSurfaceDimension) ||
                (resolution.Height > MaxSurfaceDimension)
            ) {
                errors.Add(item: $"{path}.session.resolution [{resolution.Width}, {resolution.Height}] must be within 1..{MaxSurfaceDimension} on each axis.");
            }
        }
    }
    // One templated line of text drawn from state (WorldScreenText's grammar): it parses, and every placeholder names a
    // declared row whose cells display. Reports the scalars its literals span; false when the line does not parse.
    private static bool TryValidateTextTemplate(WorldDefinition definition, string line, string path, List<string> errors, out int literalRunes) {
        literalRunes = 0;

        if (!WorldScreenText.TryParse(error: out var error, line: line, segments: out var segments)) {
            errors.Add(item: $"{path} {error}.");

            return false;
        }

        foreach (var segment in segments) {
            if (!segment.IsPlaceholder) {
                foreach (var _ in segment.Text.EnumerateRunes()) {
                    literalRunes++;
                }
                continue;
            }

            var binding = StateBinding.Parse(token: segment.Text)!.Value;
            var row = definition.State.FirstOrDefault(predicate: row => (row.Name.Value == binding.Row));

            if (row is null) {
                errors.Add(item: $"{path} placeholder '{{{segment.Text}}}' names no state row '{binding.Row}'.");
            } else if (row.Kind is not (CellKind.Int or CellKind.Fixed or CellKind.Bool or CellKind.Text)) {
                errors.Add(item: $"{path} placeholder '{{{segment.Text}}}' requires an Int, Fixed, Bool or Text row, not {row.Kind}.");
            }
        }

        return true;
    }
    // The decal-text source gate: the grid must fit the engine's per-screen decal cell budget, every authored line
    // must fit after unescaping its literals; dynamic state expansions clip to the bounded grid, even after growth.
    // Every placeholder names a declared displayable row. The font and colors resolve through their catalogs.
    private static void ValidateTextSource(WorldDefinition definition, WorldScreenSource.Text text, string path, HashSet<string> fontNames, bool hasTextCatalog, List<string> errors) {
        if (!hasTextCatalog) {
            errors.Add(item: $"{path}.text requires the world to declare a text font catalog.");
        } else if (
            (text.Font is { } font) &&
            !fontNames.Contains(item: font)
        ) {
            errors.Add(item: $"{path}.text font '{font}' names no text.fonts row.");
        }

        if (text.Lines is not { Count: > 0 } lines) {
            errors.Add(item: $"{path}.text.lines requires at least one row.");

            return;
        }

        var widestLine = 0;

        for (var index = 0; (index < lines.Count); index++) {
            if (lines[index] is not { } line) {
                errors.Add(item: $"{path}.text.lines[{index}] is required.");

                return;
            }

            if (!TryValidateTextTemplate(definition: definition, errors: errors, line: line, literalRunes: out var runeCount, path: $"{path}.text.lines[{index}]")) {
                continue;
            }

            widestLine = Math.Max(
                val1: widestLine,
                val2: runeCount
            );
        }

        var (columns, rows) = WorldScreenText.Grid(text: text, width: widestLine);

        if (
            (text.Columns is { } authoredColumns) &&
            (authoredColumns < 1)
        ) {
            errors.Add(item: $"{path}.text.columns {authoredColumns} must be at least 1.");
        } else if (widestLine > columns) {
            errors.Add(item: $"{path}.text a line spans {widestLine} scalars, wider than the {columns}-column grid.");
        }

        if (
            (text.Rows is { } authoredRows) &&
            (authoredRows < 1)
        ) {
            errors.Add(item: $"{path}.text.rows {authoredRows} must be at least 1.");
        } else if (lines.Count > rows) {
            errors.Add(item: $"{path}.text authors {lines.Count} lines, taller than the {rows}-row grid.");
        }

        if (
            (columns > 0) &&
            (rows > 0) &&
            ((((long)columns) * rows) > Puck.SignedDistance.SdfScreenDecalLayout.MaxScreenDecalCells)
        ) {
            errors.Add(item: $"{path}.text grid {columns}x{rows} exceeds the {Puck.SignedDistance.SdfScreenDecalLayout.MaxScreenDecalCells}-cell per-screen decal budget.");
        }

        if (
            (text.Foreground is { } foreground) &&
            !IsColor(
            definition: definition,
            value: foreground
        )
        ) {
            errors.Add(item: $"{path}.text.foreground {WorldColor.Grammar}.");
        }

        if (
            (text.Background is { } background) &&
            !IsColor(
            definition: definition,
            value: background
        )
        ) {
            errors.Add(item: $"{path}.text.background {WorldColor.Grammar}.");
        }
    }
    // The window composition (PRESENTATION-ONLY): the seat rig valid, layout names unique, slot rects inside
    // [0,1] and non-degenerate, and every named-camera slot resolving against the authored camera set. ABSENT is a
    // seatless document's right — the engine ships no rig, so a census implying a body must author one.
    private static void ValidateViews(WorldViewDefaults? views, WorldDefinition definition, int capacity, HashSet<string> cameras, ISet<string> placementIds, ISet<string> dynamicsNames, ISet<string> curveNames, List<string> errors) {
        if (views is null) {
            if (capacity > 0) {
                errors.Add(item: $"views is required when bodies.capacity ({capacity}) is nonzero; the engine declares no seat rig (author one, or name a basis document that does).");
            }

            return;
        }

        // A document that seats no body looks through no seat rig, so it may author layouts and pipelines alone. A seat
        // rig that reaches an orbit op takes live yaw and pitch input, which seatControl bounds; one that reaches none
        // frames a fixed view, which no look input moves, and may leave seatControl out.
        if (views.SeatRigRaw is null) {
            if (capacity > 0) {
                errors.Add(item: $"views.seatRig is required when bodies.capacity ({capacity}) is nonzero; the engine declares no seat rig (author one, or name a basis document that does).");
            } else if (views.SeatControlRaw is not null) {
                errors.Add(item: "views.seatControl is authored beside views.seatRig or not at all.");
            }
        }
        if (views.SeatRigRaw is { } seatRig) {
            ValidateProgram(
                curveNames: curveNames,
                definition: definition,
                dynamicsNames: dynamicsNames,
                errors: errors,
                path: "views.seatRig",
                placementIds: placementIds,
                program: seatRig
            );
            if (views.SeatControlRaw is { } seatControl) {
                ValidateSeatControl(
                    control: seatControl,
                    errors: errors,
                    path: "views.seatControl"
                );
            } else if (WorldCameraPrograms.SeatOrbit(views: views) is not null) {
                errors.Add(item: "views.seatControl is required beside a views.seatRig that reaches an 'orbit' op, its own or through its select's default or its blend's 'a' among the views section's programs: the orbit takes live yaw and pitch input, which seatControl bounds. A rig that reaches no orbit frames a fixed view and needs none.");
            }
        }

        for (var index = 0; (index < views.Programs.Count); index++) {
            ValidateProgram(
                curveNames: curveNames,
                definition: definition,
                dynamicsNames: dynamicsNames,
                errors: errors,
                path: $"views.programs[{index}]",
                placementIds: placementIds,
                program: views.Programs[index]
            );
        }

        if ((views.DefaultCamera is { } defaultCamera) && !cameras.Contains(item: defaultCamera)) {
            errors.Add(item: $"views.defaultCamera names camera '{defaultCamera}', which is not declared in cameras.");
        }
        if (views.PatrolSamples is { } samples && (samples.Count > WorldPatrolSample.MaxAdditional ||
            samples.Any(sample => !(sample.X >= 0f && sample.X <= 1f && sample.Y >= 0f && sample.Y <= 1f)))) {
            errors.Add(item: $"views.patrolSamples accepts up to {WorldPatrolSample.MaxAdditional} viewport points with coordinates in [0, 1].");
        }

        var graphNames = ValidateGraphs(
            cameras: cameras,
            definition: definition,
            errors: errors,
            views: views
        );

        var names = new HashSet<string>(comparer: StringComparer.Ordinal);
        var layouts = views.Layouts;

        for (var index = 0; (index < layouts.Count); index++) {
            var layout = layouts[index];
            var path = $"views.layouts[{index}]";

            if (layout is null) {
                errors.Add(item: $"{path} is required.");

                continue;
            }

            RequireUniqueName(
                value: layout.Name,
                seen: names,
                path: path,
                field: "name",
                errors: errors
            );

            if (layout.SeatCount < 0) {
                errors.Add(item: $"{path}.seatCount {layout.SeatCount} must be non-negative.");
            }

            if (layout.Transition is { } transition) {
                RequireViewTransition(
                    errors: errors,
                    path: $"{path}.transition",
                    transition: transition
                );
            }

            var slots = layout.Slots;

            if (slots.Count == 0) {
                errors.Add(item: $"{path}.slots must declare at least one slot.");
            }

            for (var slotIndex = 0; (slotIndex < slots.Count); slotIndex++) {
                var slot = slots[slotIndex];
                var slotPath = $"{path}.slots[{slotIndex}]";

                if (
                    !float.IsFinite(f: slot.X) ||
                    !float.IsFinite(f: slot.Y) ||
                    !float.IsFinite(f: slot.Width) ||
                    !float.IsFinite(f: slot.Height) ||
                    (slot.X < 0f) ||
                    (slot.Y < 0f) ||
                    (slot.Width <= 0f) ||
                    (slot.Height <= 0f) ||
                    ((slot.X + slot.Width) > 1.0001f) ||
                    ((slot.Y + slot.Height) > 1.0001f)
                ) {
                    errors.Add(item: $"{slotPath} rect must lie within [0, 1] with positive extents.");
                }

                if (
                    (slot.Camera is not null) &&
                    (slot.Instance is not null)
                ) {
                    errors.Add(item: $"{slotPath} must author at most one of camera/instance.");
                } else if (
                    (slot.Instance is { } instance) &&
                    !graphNames.Contains(item: instance)
                ) {
                    errors.Add(item: $"{slotPath}.instance '{instance}' names no views.graphs row.");
                } else if (
                    (slot.Camera is { } camera) &&
                    !cameras.Contains(item: camera)
                ) {
                    errors.Add(item: $"{slotPath}.camera '{camera}' names no camera row.");
                }
            }
        }
    }
}
