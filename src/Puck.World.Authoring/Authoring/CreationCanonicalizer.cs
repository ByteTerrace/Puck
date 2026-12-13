using System.Numerics;
using Puck.Assets.Documents;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.World.Authoring;

/// <summary>
/// THE strict validate → normalize → canonicalize boundary every <see cref="CreationDocument"/> crosses before it is
/// trusted, persisted, or embedded — the one public canonicalization pipeline: strict schema, no silent relabel;
/// doc and hash always come from the same call. Every consumer rides this exclusively — a world's compose boundary
/// canonicalizes an upserted creation row through <see cref="Canonicalize"/> and validates a loaded one through
/// <see cref="Validate"/>; nothing anywhere deserializes a creation without crossing it.
/// </summary>
public static partial class CreationCanonicalizer {
    // The default extrude half-depth a text run relies on when it declares none, and the floors every run clamps to —
    // a zero-depth glyph slab has no relief (it would be coplanar with the surface), so the depth is floored positive.
    private const float MinTextDepth = 0.001f;
    private const float MinTextEmHeight = 0.01f;

    private static readonly HashSet<string> KnownMemberNames = new(comparer: StringComparer.OrdinalIgnoreCase) {
        "schema", "name", "palette", "shapes", "frames", "chains", "cameras", "behavior", "textRuns", "parts",
        "noise", "drivers", "effectors", "clips",
    };

    // The behavior manifest normalizes to a canonical locomotion member name and drops a face/sound naming a missing
    // shape. A manifest that is entirely default (walk, no faces, no sounds) collapses to null so a creation without
    // behavioral facts round-trips byte-identically to one that never carried the manifest at all.
    private static CreationBehaviorDocument? NormalizeBehavior(CreationBehaviorDocument? behavior, HashSet<int> shapeIds) {
        if (behavior is null) {
            return null;
        }

        var locomotion = (behavior.Locomotion?.ToLowerInvariant() switch {
            "swim" => "swim",
            "hover" => "hover",
            _ => "walk",
        });

        List<CreationFaceDocument>? faces = null;

        if (behavior.Faces is { Count: > 0 } sourceFaces) {
            faces = new List<CreationFaceDocument>(capacity: sourceFaces.Count);

            foreach (var face in sourceFaces) {
                // A face may name a specific shape surface or the creation's canonical face (null/-1). A named shape
                // that is missing drops the face (its surface is not there).
                if (
                    (face.ShapeId is { } shapeId) &&
                    (shapeId >= 0) &&
                    !shapeIds.Contains(item: shapeId)
                ) {
                    continue;
                }

                faces.Add(item: face with {
                    DefaultSource = ((face.DefaultSource is { Length: > 0 } source)
                    ? source
                    : null),
                    Name = ((face.Name is { Length: > 0 } name)
                    ? name
                    : "face"),
                    ShapeId = (((face.ShapeId is { } id) && (id >= 0))
                    ? (int?)id
                    : null),
                });
            }
        }

        var sounds = NormalizeSounds(
            sounds: behavior.Sounds,
            shapeIds: shapeIds
        );
        // False is the default, so it normalizes to absent.
        var reducedRate = ((behavior.ReducedRateAtDistance == true) ? (bool?)true : null);
        // A rest rate that is not finite and positive is none; one of every frame or faster holds nothing.
        var restRate = (((behavior.RestRate is { } rest) && float.IsFinite(f: rest) && (rest > 0f) && (rest < 60f)) ? (float?)rest : null);

        // Fully default → null (byte-stable round-trip with a manifest-less creation).
        if (
            string.Equals(
            a: locomotion,
            b: "walk",
            comparisonType: StringComparison.Ordinal
        ) &&
            (faces is not { Count: > 0 }) &&
            (sounds is not { Count: > 0 }) &&
            (reducedRate is null) &&
            (restRate is null) &&
            (behavior.FlowBend is not { Distance: > 0f })
        ) {
            return null;
        }

        return new CreationBehaviorDocument(
            Faces: faces,
            Locomotion: locomotion,
            ReducedRateAtDistance: reducedRate,
            RestRate: restRate,
            Sounds: sounds,
            FlowBend: (behavior.FlowBend is { Distance: > 0f } bend ? bend : null)
        );
    }
    // A creation camera rides one of the creation's own shapes; a camera naming a missing shape (or carrying a
    // non-finite offset) is dropped, mirroring the chain rule. Optional angles/fov coerce to finite; the feed name
    // defaults to null (the consumer falls back to the eye id).
    private static List<CreationCameraDocument>? NormalizeCreationCameras(IReadOnlyList<CreationCameraDocument>? cameras, HashSet<int> shapeIds) {
        if (cameras is not { Count: > 0 } sourceCameras) {
            return null;
        }

        var normalized = new List<CreationCameraDocument>(capacity: sourceCameras.Count);

        foreach (var camera in sourceCameras) {
            if (
                !shapeIds.Contains(item: camera.ShapeId) ||
                !VectorFunctions.IsFinite(vector: camera.Position)
            ) {
                continue;
            }

            normalized.Add(item: camera with {
                Feed = ((camera.Feed is { Length: > 0 } feed)
                ? feed
                : null),
                Focus = (((camera.Focus is { } focus) && float.IsFinite(f: focus))
                ? (float?)MathF.Max(
                    x: focus,
                    y: 0.01f
                )
                : null),
                Fov = (((camera.Fov is { } fov) && float.IsFinite(f: fov))
                ? (float?)Math.Clamp(
                    max: 170f,
                    min: 1f,
                    value: fov
                )
                : null),
                Pitch = (((camera.Pitch is { } pitch) && float.IsFinite(f: pitch))
                ? (float?)Math.Clamp(
                    max: 85f,
                    min: -85f,
                    value: pitch
                )
                : null),
                Yaw = (((camera.Yaw is { } yaw) && float.IsFinite(f: yaw))
                ? (float?)yaw
                : null),
            });
        }

        return ((normalized.Count > 0)
            ? normalized
            : null
        );
    }
    // A sound naming a missing shape drops (the faces rule — its emission point is not there); the survivors carry a
    // defaulted name, a clamped level, and the inline patch normalized through the synth family's own pipeline (so
    // the creation hash always covers the patch's canonical form). An empty result collapses to null (byte-stable
    // round-trip with a sound-free creation).
    private static List<CreationSoundDocument>? NormalizeSounds(IReadOnlyList<CreationSoundDocument>? sounds, HashSet<int> shapeIds) {
        if (sounds is not { Count: > 0 } source) {
            return null;
        }

        var normalized = new List<CreationSoundDocument>(capacity: source.Count);

        foreach (var sound in source) {
            if (
                (sound.ShapeId is { } shapeId) &&
                (shapeId >= 0) &&
                !shapeIds.Contains(item: shapeId)
            ) {
                continue;
            }

            normalized.Add(item: sound with {
                Level = Math.Clamp(
                value: (sound.Level ?? 1f),
                max: CreationSoundDocument.MaxLevel,
                min: 0f
            ),
                Name = ((sound.Name is { Length: > 0 } name)
                ? name
                : "sound"),
                Patch = SynthPatchCanonicalizer.Normalize(document: sound.Patch),
                ShapeId = (((sound.ShapeId is { } id) && (id >= 0))
                ? (int?)id
                : null),
            });
        }

        return ((normalized.Count > 0)
            ? normalized
            : null
        );
    }
    // Text runs normalize to a canonical mode name, a clamped material slot / positive depth+em, and a normalized
    // rotation; an empty-text run drops (it carries no geometry). A fully absent list collapses to null so a text-free
    // creation round-trips byte-identically (the member is JsonIgnore-when-null too).
    private static List<TextRunDocument>? NormalizeTextRuns(IReadOnlyList<TextRunDocument>? textRuns) {
        if (textRuns is not { Count: > 0 } source) {
            return null;
        }

        var normalized = new List<TextRunDocument>(capacity: source.Count);

        foreach (var run in source) {
            if (run.Text is not { Length: > 0 } text) {
                continue;
            }

            normalized.Add(item: run with {
                // The baseline is the absent anchor's meaning, so it is written by leaving the anchor out.
                Anchor = ((run.Anchor == TextRunDocument.AnchorNames[0]) ? null : run.Anchor),
                Align = (string.Equals(
                a: run.Align,
                b: TextRunDocument.AlignCenter,
                comparisonType: StringComparison.OrdinalIgnoreCase
            )
                ? TextRunDocument.AlignCenter
                : (string.Equals(
                    a: run.Align,
                    b: TextRunDocument.AlignRight,
                    comparisonType: StringComparison.OrdinalIgnoreCase
                )
                    ? TextRunDocument.AlignRight
                    : null)),
                Depth = MathF.Max(
                x: run.Relief,
                y: MinTextDepth
            ),
                EmHeight = MathF.Max(
                x: run.EmHeight,
                y: MinTextEmHeight
            ),
                LineSpacing = ((run.LineSpacing is { } lineSpacing)
                ? Math.Clamp(
                    max: TextRunDocument.MaxLineSpacing,
                    min: TextRunDocument.MinLineSpacing,
                    value: lineSpacing
                )
                : null),
                Material = Math.Clamp(
                value: (run.Material ?? 0),
                max: (CreationDocument.PaletteSize - 1),
                min: 0
            ),
                MaxWidth = (((run.MaxWidth is { } maxWidth) && (maxWidth > 0f))
                ? maxWidth
                : null),
                Mode = (string.Equals(
                a: run.Mode,
                b: TextRunDocument.ModeEngrave,
                comparisonType: StringComparison.OrdinalIgnoreCase
            )
                ? TextRunDocument.ModeEngrave
                : TextRunDocument.ModeEmboss),
                Rotation = NormalizeRotation(rotation: run.Rotation),
                Text = text,
                Tracking = ((run.Tracking is { } tracking)
                ? Math.Clamp(
                    max: TextRunDocument.MaxTracking,
                    min: -TextRunDocument.MaxTracking,
                    value: tracking
                )
                : null),
            });
        }

        return ((normalized.Count > 0)
            ? normalized
            : null
        );
    }
    // A creation's name doubles as its handle wherever one is needed (a world row id, a save file stem), so
    // normalization narrows it to letters, digits, dashes, and underscores here — at the ONE place a creation's name
    // is decided — rather than leaving every consumer to re-derive a safe form of it.
    private static string SanitizeName(string name) {
        var builder = new System.Text.StringBuilder(capacity: name.Length);

        foreach (var character in name) {
            _ = builder.Append(value: ((char.IsAsciiLetterOrDigit(c: character) || (character is '-' or '_'))
                ? character
                : '-'));
        }

        return ((builder.Length > 0)
            ? builder.ToString()
            : "creation"
        );
    }
    private static void ValidateBehavior(CreationDocument document, List<DocumentValidationError> errors) {
        if (document.FinestDetail is { } finest && !(finest is >= CreationDocument.MinFinestDetail and <= CreationDocument.MaxFinestDetail)) {
            errors.Add(new(Message: $"A creation's finest detail lies between {CreationDocument.MinFinestDetail} and {CreationDocument.MaxFinestDetail} metres.", Path: "finestDetail"));
        }
        if (document.Behavior?.FlowBend is { } bend) {
            if (!float.IsFinite(bend.Height) || (bend.Height <= 0f) || !float.IsFinite(bend.Distance) || (bend.Distance < 0f)) {
                errors.Add(new(Message: "Flow bend requires a positive finite height and a non-negative finite distance.", Path: "behavior.flowBend"));
            }
            if (bend.Distance > 0f &&
                (document.Palette is not { } palette || (uint)bend.Slot >= (uint)Math.Min(palette.Count, CreationDocument.PaletteSize) ||
                 palette[bend.Slot].Flow is not { Frame: SdfFlowFrame.World } flow ||
                 flow.Lane is < SdfLanes.FirstWorld || flow.CoverageLane is < SdfLanes.FirstWorld)) {
                errors.Add(new(Message: "Flow bend requires a world-space palette flow with world lanes or constant values.", Path: "behavior.flowBend.slot"));
            }
        }
        if (document.Behavior?.Faces is { Count: > 0 } faces) {
            var faceNames = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);

            for (var i = 0; (i < faces.Count); i++) {
                var name = ((faces[i].Name is { Length: > 0 } faceName)
                    ? faceName
                    : "face"
                );

                if (!faceNames.Add(item: name)) {
                    errors.Add(item: new(
                        Message: $"face name '{name}' collides with another face.",
                        Path: $"behavior.faces[{i}].name"
                    ));
                }
            }
        }

        ValidateSounds(
            document: document,
            errors: errors
        );
    }
    private static void ValidateCameras(CreationDocument document, List<DocumentValidationError> errors) {
        if (document.Cameras is not { Count: > 0 } cameras) {
            return;
        }

        var cameraIds = new HashSet<int>();
        var feedNames = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);

        for (var i = 0; (i < cameras.Count); i++) {
            var camera = cameras[i];

            if (!cameraIds.Add(item: camera.Id)) {
                errors.Add(item: new(
                    Path: $"cameras[{i}].id",
                    Message: $"duplicate camera id {camera.Id}."
                ));
            }
            if (!VectorFunctions.IsFinite(vector: camera.Position)) {
                errors.Add(item: new(
                    Message: "position is non-finite.",
                    Path: $"cameras[{i}].position"
                ));
            }

            var feed = ((camera.Feed is { Length: > 0 } name)
                ? name
                : camera.Id.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)
            );

            if (!feedNames.Add(item: feed)) {
                errors.Add(item: new(
                    Message: $"feed name '{feed}' collides with another camera's feed.",
                    Path: $"cameras[{i}].feed"
                ));
            }
        }
    }
    private static void ValidateChains(CreationDocument document, List<DocumentValidationError> errors) {
        if (document.Chains is not { Count: > 0 } chains) {
            return;
        }

        var chainIds = new HashSet<int>();

        for (var i = 0; (i < chains.Count); i++) {
            if (!chainIds.Add(item: chains[i].Id)) {
                errors.Add(item: new(
                    Path: $"chains[{i}].id",
                    Message: $"duplicate chain id {chains[i].Id}."
                ));
            }
        }
    }
    private static void ValidateDrivers(CreationDocument document, List<DocumentValidationError> errors) {
        if (document.Drivers is not { Count: > 0 } drivers) {
            return;
        }

        var names = new HashSet<string>(comparer: StringComparer.Ordinal);
        AuthoredPartTable? parts = null;

        for (var i = 0; (i < drivers.Count); i++) {
            var driver = drivers[i];

            if (string.IsNullOrWhiteSpace(value: driver.Name)) {
                errors.Add(item: new(
                    Message: "name is empty.",
                    Path: $"drivers[{i}].name"
                ));
            } else if (!names.Add(item: driver.Name)) {
                errors.Add(item: new(
                    Message: $"duplicate driver name '{driver.Name}'.",
                    Path: $"drivers[{i}].name"
                ));
            }
            if (!CreationDriverDocument.IsSignal(signal: driver.Signal)) {
                errors.Add(item: new(
                    Message: $"signal '{driver.Signal}' is not recognized; the signals are '{CreationDriverDocument.SignalPlanarTravel}', '{CreationDriverDocument.SignalTravel}', '{CreationDriverDocument.SignalTime}', '{CreationDriverDocument.SignalSpeed}', '{CreationDriverDocument.SignalVerticalSpeed}', '{CreationDriverDocument.SignalTurnRate}', '{CreationDriverDocument.SignalTravelDirection}', '{CreationDriverDocument.SignalLateralAcceleration}', '{CreationDriverDocument.SignalForwardAcceleration}', '{DocumentIdentifier.ReferencePrefix}<row>[.<key>]', and '{CreationDriverDocument.SignalDriverPrefix}<driver>'.",
                    Path: $"drivers[{i}].signal"
                ));
            } else if (CreationDriverDocument.TryDriverSignal(
                name: out var source,
                signal: driver.Signal
            )) {
                RequireEarlierDriver(
                    drivers: drivers,
                    errors: errors,
                    index: i,
                    name: source,
                    path: $"drivers[{i}].signal"
                );
            }
            if (driver.Dynamics is { } dynamics) {
                if (string.IsNullOrWhiteSpace(value: dynamics)) {
                    errors.Add(item: new(Message: "dynamics is empty; name a dynamics row or omit it.", Path: $"drivers[{i}].dynamics"));
                } else if (CreationDriverDocument.Integrates(signal: driver.Signal) || CreationDriverDocument.TryDriverSignal(
                    name: out _,
                    signal: driver.Signal
                )) {
                    errors.Add(item: new(
                        Message: $"dynamics cannot follow the signal '{driver.Signal}': its phase is a running cycle, not a level a response can ease toward.",
                        Path: $"drivers[{i}].dynamics"
                    ));
                }
            }
            for (var curve = 0; (curve < (driver.CadenceBy?.Count ?? 0)); curve++) {
                ValidateDriverCurve(
                    curve: driver.CadenceBy![curve],
                    drivers: drivers,
                    errors: errors,
                    index: i,
                    path: $"drivers[{i}].cadenceBy[{curve}]"
                );
            }
            for (var curve = 0; (curve < (driver.WeightBy?.Count ?? 0)); curve++) {
                ValidateDriverCurve(
                    curve: driver.WeightBy![curve],
                    drivers: drivers,
                    errors: errors,
                    index: i,
                    path: $"drivers[{i}].weightBy[{curve}]"
                );
            }
            ValidateBlendSeconds(blendIn: driver.BlendInSeconds, blendOut: driver.BlendOutSeconds, errors: errors, path: $"drivers[{i}]");
            if (
                (driver.Cadence.Reference is null) &&
                (!float.IsFinite(f: driver.Cadence.Value) ||
                (MathF.Abs(x: driver.Cadence.Value) > CreationDriverDocument.MaxCadence))
            ) {
                errors.Add(item: new(
                    Message: $"cadence {driver.Cadence.Value} is outside ±{CreationDriverDocument.MaxCadence}.",
                    Path: $"drivers[{i}].cadence"
                ));
            }

            ValidateGate(
                errors: errors,
                gate: driver.When,
                path: $"drivers[{i}].when"
            );
            if (driver.Lead is { } lead) {
                if (string.IsNullOrWhiteSpace(value: lead)) {
                    errors.Add(item: new(Message: "lead is empty; name a world input channel, or omit it.", Path: $"drivers[{i}].lead"));
                } else if (!CreationDriverDocument.IsStateSignal(signal: driver.Signal)) {
                    errors.Add(item: new(Message: $"lead '{lead}' needs a state-cell signal: a guess stands in for the cell the seat's input will change, and signal '{driver.Signal}' reads none.", Path: $"drivers[{i}].lead"));
                }
            }
            if (driver.LeadSeconds is { } leadSeconds) {
                if (driver.Lead is null) {
                    errors.Add(item: new(Message: "leadSeconds bounds a guess, and this driver names no lead.", Path: $"drivers[{i}].leadSeconds"));
                } else if (!float.IsFinite(f: leadSeconds) || (leadSeconds <= 0f)) {
                    errors.Add(item: new(Message: "leadSeconds must be finite and positive.", Path: $"drivers[{i}].leadSeconds"));
                }
            }
            var cycles = (CreationDriverDocument.Integrates(signal: driver.Signal) || CreationDriverDocument.TryDriverSignal(name: out _, signal: driver.Signal));

            if (driver.Limit is { } limit) {
                if (!float.IsFinite(f: limit) || (limit <= 0f)) {
                    errors.Add(item: new(Message: "limit must be finite and positive.", Path: $"drivers[{i}].limit"));
                } else if (cycles) {
                    errors.Add(item: new(
                        Message: $"limit cannot bound the signal '{driver.Signal}': its phase is a running cycle, not a level.",
                        Path: $"drivers[{i}].limit"
                    ));
                }
            }
            if (driver.Range is { } range) {
                if (range.Reference is not null) {
                    errors.Add(item: new(Message: "range must be two literal numbers [from, to].", Path: $"drivers[{i}].range"));
                } else if (!float.IsFinite(f: range.Value.X) || !float.IsFinite(f: range.Value.Y) || (range.Value.X == range.Value.Y)) {
                    errors.Add(item: new(Message: "range must be two finite, different numbers [from, to].", Path: $"drivers[{i}].range"));
                } else if (cycles) {
                    errors.Add(item: new(
                        Message: $"range cannot map the signal '{driver.Signal}': its phase is a running cycle, not a level.",
                        Path: $"drivers[{i}].range"
                    ));
                }
            }
            if (driver.Mode is not (null or CreationDriverDocument.ModeAdd or CreationDriverDocument.ModeReplace)) {
                errors.Add(item: new(Message: $"mode '{driver.Mode}' is not recognized; the modes are '{CreationDriverDocument.ModeAdd}' and '{CreationDriverDocument.ModeReplace}'.", Path: $"drivers[{i}].mode"));
            }
            if (driver.Parts is { } mask) {
                parts ??= CreationPartCompiler.Resolve(document: document, refuse: static (_, _) => { });

                for (var entry = 0; (entry < mask.Count); entry++) {
                    if ((mask[entry] is not { } part) || !parts.TryCover(partId: part, shapes: out _)) {
                        errors.Add(item: new(Message: $"names no part '{mask[entry]}'; a mask names the creation's parts.", Path: $"drivers[{i}].parts[{entry}]"));
                    }
                }
            }
        }
    }
    // A driver reads only drivers declared before it, so one pass in declaration order advances every source before
    // its readers and a reading can never cycle — the rule a shape's parent follows.
    private static void RequireEarlierDriver(IReadOnlyList<CreationDriverDocument> drivers, List<DocumentValidationError> errors, int index, string name, string path) {
        for (var earlier = 0; (earlier < index); earlier++) {
            if (string.Equals(
                a: drivers[earlier].Name,
                b: name,
                comparisonType: StringComparison.Ordinal
            )) {
                return;
            }
        }

        errors.Add(item: new(
            Message: $"names no driver '{name}' declared before this one; a driver reads only earlier drivers.",
            Path: path
        ));
    }
    private static void ValidateDriverCurve(CreationDriverCurveDocument curve, IReadOnlyList<CreationDriverDocument> drivers, List<DocumentValidationError> errors, int index, string path) {
        RequireEarlierDriver(
            drivers: drivers,
            errors: errors,
            index: index,
            name: curve.Driver,
            path: $"{path}.driver"
        );

        if (string.IsNullOrWhiteSpace(value: curve.Curve)) {
            errors.Add(item: new(
                Message: "curve is empty; name a curves row.",
                Path: $"{path}.curve"
            ));
        }
    }
    // Whether `descendant` reaches `ancestor` by walking `parent`. A parent is validated to be declared earlier, so
    // the walk strictly decreases and terminates even on a document that bypassed that check.
    private static bool DescendsFrom(IReadOnlyList<ShapeDocument> shapes, CreationShapeLookup lookup, int descendant, int ancestor) {
        var cursor = descendant;

        while (cursor > ancestor) {
            var next = lookup.Find(name: shapes[cursor].Parent);

            if (next >= cursor) {
                return false;
            }

            cursor = next;
        }

        return (cursor == ancestor);
    }
    private static void ValidateEffectors(CreationDocument document, CreationShapeLookup lookup, List<DocumentValidationError> errors) {
        if (document.Effectors is not { Count: > 0 } effectors) {
            return;
        }

        var shapes = (document.Shapes ?? []);
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);

        for (var i = 0; (i < effectors.Count); i++) {
            var effector = effectors[i];
            var path = $"effectors[{i}]";

            if (string.IsNullOrWhiteSpace(value: effector.Name)) {
                errors.Add(item: new(
                    Message: "name is empty.",
                    Path: $"{path}.name"
                ));
            } else if (!names.Add(item: effector.Name)) {
                errors.Add(item: new(
                    Message: $"duplicate effector name '{effector.Name}'.",
                    Path: $"{path}.name"
                ));
            }

            ValidateGate(
                errors: errors,
                gate: effector.When,
                path: $"{path}.when"
            );

            if (
                (effector.Weight is { Reference: null } weight) &&
                (!float.IsFinite(f: weight.Value) ||
                (weight.Value < 0f) ||
                (weight.Value > 1f))
            ) {
                errors.Add(item: new(
                    Message: $"weight {weight.Value} is outside [0, 1].",
                    Path: $"{path}.weight"
                ));
            }
            if ((effector.Align is { } align) && (!float.IsFinite(f: align) || (align < 0f) || (align > 1f))) {
                errors.Add(item: new(Message: $"align {align} is outside [0, 1].", Path: $"{path}.align"));
            }

            ValidateEffectorChain(
                effector: effector,
                errors: errors,
                lookup: lookup,
                path: path,
                shapes: shapes
            );
            ValidateEffectorTarget(
                errors: errors,
                lookup: lookup,
                path: $"{path}.target",
                target: effector.Target
            );
            ValidateEffectorPlant(
                document: document,
                errors: errors,
                path: $"{path}.plant",
                plant: effector.Plant
            );
            ValidateBlendSeconds(blendIn: effector.BlendInSeconds, blendOut: effector.BlendOutSeconds, errors: errors, path: path);
            if (effector.WeightBy is { } weightBy) {
                RequireDeclaredDriver(document: document, errors: errors, name: weightBy.Driver, path: $"{path}.weightBy.driver");
                if (string.IsNullOrWhiteSpace(value: weightBy.Curve)) {
                    errors.Add(item: new(Message: "curve is empty; name a curves row.", Path: $"{path}.weightBy.curve"));
                }
            }
        }

        ValidateEffectorWrites(document: document, errors: errors, lookup: lookup);
    }
    // The refusals stated over each effector's compiled writes (CreationRigEffector.Writes): a target on the creation's
    // own shape must be final for the effector that reads it, and an owner's mask must cover what its effector writes.
    private static void ValidateEffectorWrites(CreationDocument document, CreationShapeLookup lookup, List<DocumentValidationError> errors) {
        var rig = CreationRig.Of(document: document);
        var effectors = rig.Effectors;
        var shapes = (document.Shapes ?? []);

        for (var i = 0; (i < effectors.Count); i++) {
            var effector = effectors[i];
            var path = $"effectors[{i}]";

            if ((effector.Owner >= 0) && (rig.Drivers[effector.Owner].Document.Parts is not null)) {
                var mask = rig.Drivers[effector.Owner].Mask;

                foreach (var shape in effector.Writes) {
                    if (!mask.Contains(value: shape)) {
                        errors.Add(item: new(Message: $"driver '{rig.Drivers[effector.Owner].Document.Name}' owns this effector, and its parts leave out shape '{CreationMotion.NameOf(document: document, index: shape)}', which the effector writes; a solve may write only inside its owner's layer, so add a part that covers the shape.", Path: $"{path}.weightBy.driver"));

                        break;
                    }
                }
            }
            if (effector.Document.Target?.Kind is not CreationEffectorTargetDocument.KindShape) {
                continue;
            }
            if (effector.Document.Plant is not null) {
                errors.Add(item: new(Message: "a plant holds a point in the world, and a point on the creation's own shape is not one; a shape target takes no plant.", Path: $"{path}.plant"));
            }

            var target = effector.TargetShape;

            if ((target < 0) || (effector.Tip < 0)) {
                continue;
            }
            foreach (var moved in effector.Bones.Append(element: effector.Tip)) {
                if (DescendsFrom(ancestor: moved, descendant: target, lookup: lookup, shapes: shapes)) {
                    errors.Add(item: new(Message: $"target shape '{effector.Document.Target.Shape}' is or hangs from '{CreationMotion.NameOf(document: document, index: moved)}', which this effector moves, so the solve would move its own target.", Path: $"{path}.target.shape"));

                    break;
                }
            }
            for (var later = (i + 1); (later < effectors.Count); later++) {
                for (var at = target; (at >= 0); at = rig.Parents[at]) {
                    if (effectors[later].Writes.Contains(value: at)) {
                        errors.Add(item: new(Message: $"effector '{effectors[later].Document.Name}', declared later, writes shape '{CreationMotion.NameOf(document: document, index: at)}', which target shape '{effector.Document.Target.Shape}' is or hangs from, so the target would not be final when this effector reads it; declare this effector after it.", Path: $"{path}.target.shape"));
                        later = effectors.Count;

                        break;
                    }
                }
            }
        }
    }
    // A driver's or an effector's blend times: finite and non-negative.
    private static void ValidateBlendSeconds(float? blendIn, float? blendOut, List<DocumentValidationError> errors, string path) {
        if ((blendIn is { } rise) && (!float.IsFinite(f: rise) || (rise < 0f))) {
            errors.Add(item: new(Message: "blendInSeconds must be finite and non-negative.", Path: $"{path}.blendInSeconds"));
        }
        if ((blendOut is { } fall) && (!float.IsFinite(f: fall) || (fall < 0f))) {
            errors.Add(item: new(Message: "blendOutSeconds must be finite and non-negative.", Path: $"{path}.blendOutSeconds"));
        }
    }
    // A name an effector reads a driver by: every driver advances before any effector solves, so any declared one serves.
    private static void RequireDeclaredDriver(CreationDocument document, string? name, List<DocumentValidationError> errors, string path) {
        if ((document.Drivers ?? []).All(predicate: row => !string.Equals(a: row.Name, b: name, comparisonType: StringComparison.Ordinal))) {
            errors.Add(item: new(Message: $"names no declared driver '{name}'.", Path: path));
        }
    }
    private static void ValidateEffectorChain(IReadOnlyList<ShapeDocument> shapes, CreationShapeLookup lookup, CreationEffectorDocument effector, List<DocumentValidationError> errors, string path) {
        var chain = (effector.Chain ?? []);

        if (chain.Count < CreationEffectorDocument.MinChainBones) {
            errors.Add(item: new(
                Message: $"{chain.Count} bones is fewer than the {CreationEffectorDocument.MinChainBones} a chain needs; one bone has no joint to bend at, which a swing already says.",
                Path: $"{path}.chain"
            ));

            return;
        }
        if (chain.Count > CreationEffectorDocument.MaxChainBones) {
            errors.Add(item: new(
                Message: $"{chain.Count} bones exceeds the {CreationEffectorDocument.MaxChainBones}-bone chain.",
                Path: $"{path}.chain"
            ));

            return;
        }

        var bones = new HashSet<string>(comparer: StringComparer.Ordinal);
        var previous = -1;
        var resolved = true;

        for (var i = 0; (i < chain.Count); i++) {
            var index = lookup.Find(name: chain[i]);

            if (index < 0) {
                errors.Add(item: new(
                    Message: $"names no shape '{chain[i]}'.",
                    Path: $"{path}.chain[{i}]"
                ));
                resolved = false;

                continue;
            }
            if (!bones.Add(item: chain[i])) {
                errors.Add(item: new(
                    Message: $"duplicate bone '{chain[i]}'.",
                    Path: $"{path}.chain[{i}]"
                ));
                resolved = false;

                continue;
            }
            if (shapes[index].Domain is { Count: > 0 }) {
                errors.Add(item: new(
                    Message: $"bone '{chain[i]}' carries domain operators — a fold rides its parent's frame and never its own solve, so it cannot be a bone.",
                    Path: $"{path}.chain[{i}]"
                ));
            }
            if (
                (previous >= 0) &&
                !DescendsFrom(
                ancestor: previous,
                descendant: index,
                lookup: lookup,
                shapes: shapes
            )
            ) {
                errors.Add(item: new(
                    Message: $"bone '{chain[i]}' does not descend from '{chain[(i - 1)]}' through parent, so the chain is not one limb.",
                    Path: $"{path}.chain[{i}]"
                ));
                resolved = false;
            }

            previous = index;
        }

        var tip = lookup.Find(name: effector.Tip);

        if (tip < 0) {
            errors.Add(item: new(
                Message: $"names no shape '{effector.Tip}'.",
                Path: $"{path}.tip"
            ));
        } else if (
            resolved &&
            (previous >= 0) &&
            !DescendsFrom(
            ancestor: previous,
            descendant: tip,
            lookup: lookup,
            shapes: shapes
        )
        ) {
            errors.Add(item: new(
                Message: $"tip '{effector.Tip}' does not descend from the chain's last bone '{chain[^1]}', so a solve could not move it.",
                Path: $"{path}.tip"
            ));
        }
    }
    private static void ValidateEffectorTarget(CreationEffectorTargetDocument? target, CreationShapeLookup lookup, List<DocumentValidationError> errors, string path) {
        if (target is null) {
            errors.Add(item: new(
                Message: "target is required.",
                Path: path
            ));

            return;
        }
        if (!CreationEffectorTargetDocument.IsKind(kind: target.Kind)) {
            errors.Add(item: new(
                Message: $"kind '{target.Kind}' is not recognized; the kinds are '{CreationEffectorTargetDocument.KindSurface}', '{CreationEffectorTargetDocument.KindBody}', '{CreationEffectorTargetDocument.KindState}', and '{CreationEffectorTargetDocument.KindShape}'.",
                Path: $"{path}.kind"
            ));

            return;
        }

        switch (target.Kind) {
            case CreationEffectorTargetDocument.KindSurface: {
                    if (target.Direction is not { } direction) {
                        errors.Add(item: new(
                            Message: "direction is required for a surface target.",
                            Path: $"{path}.direction"
                        ));
                    } else if (!VectorFunctions.IsFinite(vector: direction)) {
                        errors.Add(item: new(
                            Message: "direction is non-finite.",
                            Path: $"{path}.direction"
                        ));
                    } else if (direction.Value == Vector3.Zero) {
                        errors.Add(item: new(
                            Message: "direction is zero, which names no direction.",
                            Path: $"{path}.direction"
                        ));
                    }
                    if (target.Reach is not { } reach) {
                        errors.Add(item: new(
                            Message: "reach is required for a surface target.",
                            Path: $"{path}.reach"
                        ));
                    } else if (
                        (reach.Reference is null) &&
                        (!float.IsFinite(f: reach.Value) ||
                        (reach.Value <= 0f) ||
                        (reach.Value > CreationEffectorTargetDocument.MaxReach))
                    ) {
                        errors.Add(item: new(
                            Message: $"reach {reach.Value} is outside (0, {CreationEffectorTargetDocument.MaxReach}] world units.",
                            Path: $"{path}.reach"
                        ));
                    }
                    if (
                        (target.Standoff is { Reference: null } standoff) &&
                        (!float.IsFinite(f: standoff.Value) ||
                        (standoff.Value < 0f) ||
                        (standoff.Value > CreationEffectorTargetDocument.MaxStandoff))
                    ) {
                        errors.Add(item: new(
                            Message: $"standoff {standoff.Value} is outside [0, {CreationEffectorTargetDocument.MaxStandoff}] world units.",
                            Path: $"{path}.standoff"
                        ));
                    }
                    if (
                        (target.Lift is { Reference: null } lift) &&
                        (!float.IsFinite(f: lift.Value) ||
                        (lift.Value < 0f) ||
                        (lift.Value > CreationEffectorTargetDocument.MaxLift))
                    ) {
                        errors.Add(item: new(
                            Message: $"lift {lift.Value} is outside [0, {CreationEffectorTargetDocument.MaxLift}] world units.",
                            Path: $"{path}.lift"
                        ));
                    }

                    break;
                }
            case CreationEffectorTargetDocument.KindBody: {
                    if ((target.Index is null) == (target.Reference is null)) {
                        errors.Add(item: new(
                            Message: "a body target names its body by exactly one of index (fixed) and reference (a state cell holding the index).",
                            Path: $"{path}.index"
                        ));
                    } else if (target.Index is < 0) {
                        errors.Add(item: new(
                            Message: $"index {target.Index} is negative.",
                            Path: $"{path}.index"
                        ));
                    } else if ((target.Reference is { } selector) && !CreationDriverDocument.IsStateSignal(signal: selector)) {
                        errors.Add(item: new(
                            Message: $"reference '{selector}' is not a '{DocumentIdentifier.ReferencePrefix}<row>[.<key>]' state reference.",
                            Path: $"{path}.reference"
                        ));
                    }
                    if ((target.Part is { } part) && string.IsNullOrWhiteSpace(value: part)) {
                        errors.Add(item: new(Message: "part is empty; name a part the target's look publishes, or omit it for the root.", Path: $"{path}.part"));
                    }
                    ValidateEffectorOffset(errors: errors, offset: target.Offset, path: path);

                    break;
                }
            case CreationEffectorTargetDocument.KindShape: {
                    if (lookup.Find(name: target.Shape) < 0) {
                        errors.Add(item: new(Message: $"names no shape '{target.Shape}'.", Path: $"{path}.shape"));
                    }
                    if (target.Direction is { } approach) {
                        if (!VectorFunctions.IsFinite(vector: approach)) {
                            errors.Add(item: new(Message: "direction is non-finite.", Path: $"{path}.direction"));
                        } else if (approach.Value == Vector3.Zero) {
                            errors.Add(item: new(Message: "direction is zero, which names no direction; omit it for none.", Path: $"{path}.direction"));
                        }
                    }
                    ValidateEffectorOffset(errors: errors, offset: target.Offset, path: path);

                    break;
                }
            default: {
                    if (!CreationDriverDocument.IsStateSignal(signal: target.Reference)) {
                        errors.Add(item: new(
                            Message: $"reference '{target.Reference}' is not a '{DocumentIdentifier.ReferencePrefix}<row>[.<key>]' state reference.",
                            Path: $"{path}.reference"
                        ));
                    }

                    break;
                }
        }
    }
    private static void ValidateEffectorOffset(DocumentVector3? offset, List<DocumentValidationError> errors, string path) {
        if (offset is null) {
            return;
        }
        if (!VectorFunctions.IsFinite(vector: offset)) {
            errors.Add(item: new(Message: "offset is non-finite.", Path: $"{path}.offset"));
        } else if (offset.Length() > CreationEffectorTargetDocument.MaxOffset) {
            errors.Add(item: new(Message: $"offset reaches {offset.Length()}, past the {CreationEffectorTargetDocument.MaxOffset}-unit bound.", Path: $"{path}.offset"));
        }
    }
    private static void ValidateEffectorPlant(CreationDocument document, CreationPlantDocument? plant, List<DocumentValidationError> errors, string path) {
        if (plant is null) {
            return;
        }
        if ((plant.SwingWeight is { } swingWeight) && (!float.IsFinite(f: swingWeight) || (swingWeight < 0f) || (swingWeight > 1f))) {
            errors.Add(item: new(Message: "swingWeight must be finite and in [0, 1].", Path: $"{path}.swingWeight"));
        }
        if (plant.Replant is { } replant) {
            if (!float.IsFinite(f: replant.Distance) || (replant.Distance <= 0f) || (replant.Distance > CreationReplantDocument.MaxDistance)) {
                errors.Add(item: new(Message: $"distance must be finite and in (0, {CreationReplantDocument.MaxDistance}].", Path: $"{path}.replant.distance"));
            }
            if (!float.IsFinite(f: replant.Seconds) || (replant.Seconds <= 0f) || (replant.Seconds > CreationReplantDocument.MaxSeconds)) {
                errors.Add(item: new(Message: $"seconds must be finite and in (0, {CreationReplantDocument.MaxSeconds}].", Path: $"{path}.replant.seconds"));
            }
            if (!float.IsFinite(f: replant.Height) || (replant.Height < 0f) || (replant.Height > CreationReplantDocument.MaxHeight)) {
                errors.Add(item: new(Message: $"height must be finite and in [0, {CreationReplantDocument.MaxHeight}].", Path: $"{path}.replant.height"));
            }
            if ((replant.Stride is { } stride) && (!float.IsFinite(f: stride) || (stride <= 0f) || (stride > CreationReplantDocument.MaxDistance))) {
                errors.Add(item: new(Message: $"stride must be finite and in (0, {CreationReplantDocument.MaxDistance}].", Path: $"{path}.replant.stride"));
            }
        }
        RequireDeclaredDriver(document: document, errors: errors, name: plant.Driver, path: $"{path}.driver");
        if (plant.Window.Reference is not null) {
            return;
        }

        var window = plant.Window.Value;

        if (
            !float.IsFinite(f: window.X) ||
            !float.IsFinite(f: window.Y) ||
            (window.X < 0f) ||
            (window.Y < 0f) ||
            (window.X >= CreationPlantDocument.TwoPi) ||
            (window.Y >= CreationPlantDocument.TwoPi)
        ) {
            errors.Add(item: new(
                Message: $"window [{window.X}, {window.Y}] is outside [0, 2π) radians; a driver's phase is wrapped, so a window past one turn names phases that never occur.",
                Path: $"{path}.window"
            ));
        }
    }
    // The token vocabulary is split across two assemblies on purpose: the BodyFacts names belong to the simulation's
    // motion vocabulary, which this document family does not reference, so only the shape of the gate and the two
    // presentation tokens are decidable here. A fact name is judged by the world validator, which sees both.
    private static void ValidateGate(IReadOnlyList<string>? gate, List<DocumentValidationError> errors, string path) {
        if (gate is not { Count: > 0 } tokens) {
            return;
        }

        if (tokens.Count > CreationDriverDocument.MaxGateTokens) {
            errors.Add(item: new(
                Message: $"{tokens.Count} tokens exceeds the {CreationDriverDocument.MaxGateTokens}-token gate.",
                Path: path
            ));
        }

        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);

        for (var i = 0; (i < tokens.Count); i++) {
            var token = tokens[i];

            if (string.IsNullOrWhiteSpace(value: token)) {
                errors.Add(item: new(
                    Message: "token is empty.",
                    Path: $"{path}[{i}]"
                ));

                continue;
            }
            if (!seen.Add(item: token)) {
                errors.Add(item: new(
                    Message: $"duplicate gate token '{token}'.",
                    Path: $"{path}[{i}]"
                ));
            }
            if (
                (tokens.Count > 1) &&
                string.Equals(
                a: token,
                b: CreationDriverDocument.WhenAlways,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                errors.Add(item: new(
                    Message: $"'{CreationDriverDocument.WhenAlways}' is the absence of a condition, so it cannot join a conjunction; drop it or drop the other tokens.",
                    Path: $"{path}[{i}]"
                ));
            }
        }

        if (
            seen.Contains(item: CreationDriverDocument.TokenMoving) &&
            seen.Contains(item: CreationDriverDocument.TokenStill)
        ) {
            errors.Add(item: new(
                Message: $"'{CreationDriverDocument.TokenMoving}' and '{CreationDriverDocument.TokenStill}' are negations, so the gate can never hold.",
                Path: path
            ));
        }
    }
    // A swing or a slide is presentation-only, so nothing downstream throws on a bad one — it would simply draw wrong
    // (a zero axis is an identity rotation, an unresolvable driver never advances, either facet beside a domain op
    // composes onto a transform nothing reads for that shape's geometry). Each of those is refused rather than folded
    // to a default: a limb that silently never moves reads as a rig defect, not as authored data.
    private static void ValidateShapeAnimation(CreationDocument document, CreationShapeLookup lookup, ShapeDocument shape, List<DocumentValidationError> errors, ErrorPath path) {
        var swings = (shape.Swings ?? []);
        var slides = (shape.Slides ?? []);

        if (shape.Parent is { } parent) {
            var index = lookup.FindReference(shape: shape);
            var parentIndex = lookup.Find(name: parent);

            if (parentIndex < 0) {
                errors.Add(item: new(
                    Message: $"names no shape '{parent}'.",
                    Path: $"{path}.parent"
                ));
            } else if (parentIndex >= index) {
                errors.Add(item: new(
                    Message: $"parent '{parent}' must be declared before the shape it carries.",
                    Path: $"{path}.parent"
                ));
            }
            // A domain-bearing shape with no own swing/slide (refused below) rides its own per-shape slot with the
            // parent's chained rigid delta instead of the identity — WorldCreationInstances.PackTransforms, ShapeEmission.Emit — so
            // its fold plane travels with the parent. CreationStampEmitter's static stamp never reads Parent at
            // all: a static placement carries no dynamic-transform buffer for a delta to ride.
        }

        if ((swings.Count + slides.Count) == 0) {
            return;
        }

        if (shape.Domain is { Count: > 0 }) {
            errors.Add(item: new(
                Message: "a fold rides its parent's frame, never its own swing — a shape carrying domain operators may not also carry an animated facet of its own.",
                Path: path
            ));
        }

        for (var i = 0; (i < swings.Count); i++) {
            var swing = swings[i];
            var swingPath = $"{path}.swings[{i}]";

            ValidateAnimationFacet(
                amplitude: swing.Amplitude,
                amplitudeUnit: "radians",
                axis: swing.Axis,
                document: document,
                driver: swing.Driver,
                errors: errors,
                maxAmplitude: ShapeSwingDocument.MaxAmplitude,
                path: swingPath,
                phase: swing.Phase,
                wave: swing.Wave
            );

            if (!VectorFunctions.IsFinite(vector: swing.Pivot)) {
                errors.Add(item: new(
                    Message: "pivot is non-finite.",
                    Path: $"{swingPath}.pivot"
                ));
            }
        }

        for (var i = 0; (i < slides.Count); i++) {
            var slide = slides[i];

            ValidateAnimationFacet(
                amplitude: slide.Amplitude,
                amplitudeUnit: "creation units",
                axis: slide.Axis,
                document: document,
                driver: slide.Driver,
                errors: errors,
                maxAmplitude: ShapeSlideDocument.MaxAmplitude,
                path: $"{path}.slides[{i}]",
                phase: slide.Phase,
                wave: slide.Wave
            );
        }
    }
    // Panel lowering owns [plate primitive, panel copy]. The creation emitter does not support that recipe for
    // a Plane, a domain-folded shape, a grouped member, or a creation whose shapes share a creation-wide scope.
    // The VM's extra scope level isolates complete text-bearing bodies; it does not change these authoring recipes.
    // The clamp checks (inset against
    // the smallest local half-extent, depth against the full extent along face) reuse the same
    // SdfSolidGeometry.HalfExtent a valid panel's own emission reads, so a document that passes here emits cleanly.
    // A glass shape bakes and draws apart from the creation's opaque shapes: a group it shares with an opaque shape would
    // bake them as one mesh, which is glass or opaque whole, and a panel is a second-material face of the one shape.
    private static void ValidateGlassShape(CreationDocument document, ShapeDocument shape, IReadOnlyList<ShapeDocument> shapes, List<DocumentValidationError> errors, int index) {
        if (!document.IsGlassShape(shape: shape)) {
            return;
        }
        if (shape.Panel is not null) {
            errors.Add(item: new(Message: "a glass shape cannot carry a panel: a panel is an opaque face of the shape it insets.", Path: $"shapes[{index}].panel"));
        }
        if ((shape.Group ?? 0) is var group and not 0) {
            for (var other = 0; (other < shapes.Count); other++) {
                if ((other != index) && ((shapes[other].Group ?? 0) == group) && !document.IsGlassShape(shape: shapes[other])) {
                    errors.Add(item: new(Message: $"a glass shape cannot share group {group} with the opaque shape '{(shapes[other].Name?.Value ?? other.ToString(provider: System.Globalization.CultureInfo.InvariantCulture))}': a group bakes as one mesh, which is glass or opaque whole.", Path: $"shapes[{index}].group"));
                    break;
                }
            }
        }
    }
    private static void ValidatePanel(CreationDocument document, ShapeDocument shape, List<DocumentValidationError> errors, ErrorPath path) {
        if (shape.Panel is not { } panel) {
            return;
        }

        if (shape.Type == SdfSolidPrimitive.Plane) {
            errors.Add(item: new(Message: "a Plane has no meaningful local face to panel.", Path: path));
        }
        if (shape.Domain is { Count: > 0 }) {
            errors.Add(item: new(Message: "a shape carrying domain operators folds the point before its own pose and its fold already owns the point/field, so a panel has no scope of its own to nest into.", Path: path));
        }
        if ((shape.Group ?? 0) != 0) {
            errors.Add(item: new(Message: $"a panel on a grouped shape (group {shape.Group}) is not supported by grouped creation emission; ungroup the shape or drop its panel.", Path: path));
        }
        if (CreationStampEmitter.RequiresScope(document: document)) {
            errors.Add(item: new(Message: "the creation already needs its own field scope (a non-Union shape blend, an engraved text run, or a noise facet elsewhere in it), whose shared shape emission does not support panels; remove the panel or the scope-forcing facet.", Path: path));
        }

        var faceIsFinite = ((panel.Face is not { } face) || VectorFunctions.IsFinite(vector: face));
        var faceIsDirection = (faceIsFinite && ((panel.Face is not { } authored) || (authored.Value != Vector3.Zero)));

        if (!faceIsFinite) {
            errors.Add(item: new(Message: "face is non-finite.", Path: $"{path}.face"));
        } else if (!faceIsDirection) {
            errors.Add(item: new(Message: "face is zero-length and names no direction; omit it for the default +Z or author a unit direction.", Path: $"{path}.face"));
        }
        if (!float.IsFinite(f: panel.Inset) || (panel.Inset < 0f)) {
            errors.Add(item: new(Message: "inset must be finite and non-negative.", Path: $"{path}.inset"));
        }
        if (!float.IsFinite(f: panel.Depth)) {
            errors.Add(item: new(Message: "depth must be finite.", Path: $"{path}.depth"));
        }

        if (
            (shape.Type == SdfSolidPrimitive.Plane) ||
            !faceIsDirection ||
            !float.IsFinite(f: panel.Inset) ||
            (panel.Inset < 0f) ||
            !float.IsFinite(f: panel.Depth)
        ) {
            return;
        }

        var lift = (shape.Lift ?? SdfLift.Extrude);
        var faceAxis = ((panel.Face is { } authoredFace)
            ? NormalizeDirection(value: authoredFace.Value)
            : ShapePanelDocument.DefaultFace
        );
        var minHalfExtent = MathF.Min(
            x: SdfSolidGeometry.HalfExtent(type: shape.Type, scale: shape.Scale, lift: lift, axis: Vector3.UnitX),
            y: MathF.Min(
                x: SdfSolidGeometry.HalfExtent(type: shape.Type, scale: shape.Scale, lift: lift, axis: Vector3.UnitY),
                y: SdfSolidGeometry.HalfExtent(type: shape.Type, scale: shape.Scale, lift: lift, axis: Vector3.UnitZ)
            )
        );

        if (panel.Inset > minHalfExtent) {
            errors.Add(item: new(Message: $"inset {panel.Inset} exceeds the shape's smallest local half-extent {minHalfExtent}, which would erode the panel to nothing.", Path: $"{path}.inset"));

            return;
        }

        // KEEP IN SYNC with ShapePanelDocument.Resolve: the copy's own full extent along the face (2·h′, read from
        // the eroded scale) is the deepest a recess floor can sit before the copy's far face drops inside the plate
        // (an enclosed void), and the farthest a raise can stand before the copy's near face clears the plate's own
        // (a detached slab) — past it the panel is a silent no-op on the surface.
        var placement = ShapePanelDocument.Resolve(
            depth: panel.Depth,
            faceAxis: faceAxis,
            inset: panel.Inset,
            lift: lift,
            scale: shape.Scale,
            type: shape.Type
        );
        var copyHalfExtent = SdfSolidGeometry.HalfExtent(type: shape.Type, scale: placement.ErodedScale, lift: lift, axis: faceAxis);
        var maxDepth = (2f * copyHalfExtent);

        if (MathF.Abs(x: panel.Depth) > maxDepth) {
            errors.Add(item: new(Message: $"depth {panel.Depth} exceeds the eroded panel copy's full extent {maxDepth} along its face (the plate's own less twice the inset); a recess deeper than that carves an enclosed void and a raise that tall floats detached.", Path: $"{path}.depth"));
        }
    }
    // A trim's own scope opens AFTER the host shape's own emission closes, so it never has to nest inside one the
    // host's own emission already opened. Grouped and creation-wide shared emission do not lower independent trim
    // copies, and domain folds own their point/field. Mirrors ValidatePanel's supported authoring recipes.
    private static void ValidateTrims(CreationDocument document, CreationShapeLookup lookup, ShapeDocument shape, List<DocumentValidationError> errors, ErrorPath path) {
        if (shape.Trims is not { Count: > 0 } trims) {
            return;
        }

        if (trims.Count > ShapeTrimDocument.MaxTrims) {
            errors.Add(item: new(Message: $"{trims.Count} entries exceeds the {ShapeTrimDocument.MaxTrims}-trim list.", Path: path));
        }
        if (shape.Domain is { Count: > 0 }) {
            errors.Add(item: new(Message: "a shape carrying domain operators folds the point before its own pose and its fold already owns the point/field, so a trim has no scope of its own to open.", Path: path));
        }
        if ((shape.Group ?? 0) != 0) {
            errors.Add(item: new(Message: $"a trim on a grouped shape (group {shape.Group}) is not supported by grouped creation emission; ungroup the shape or drop its trims.", Path: path));
        }
        if (CreationStampEmitter.RequiresScope(document: document)) {
            errors.Add(item: new(Message: "the creation already needs its own field scope (a non-Union shape blend, an engraved text run, or a noise facet elsewhere in it), whose shared shape emission does not support trims; remove the trims or the scope-forcing facet.", Path: path));
        }

        var shapes = (document.Shapes ?? []);
        var hostIndex = lookup.FindReference(shape: shape);

        for (var i = 0; (i < trims.Count); i++) {
            var trim = trims[i];
            var trimPath = $"{path}[{i}]";
            var referenceIndex = lookup.Find(name: trim.Shape, includeUnnamed: true);

            if (referenceIndex < 0) {
                errors.Add(item: new(Message: $"names no shape '{trim.Shape}'.", Path: $"{trimPath}.shape"));
            } else if (referenceIndex >= hostIndex) {
                errors.Add(item: new(Message: $"reference '{trim.Shape}' must be declared before the shape it trims.", Path: $"{trimPath}.shape"));
            } else {
                // The reference is re-emitted under its own frame (IShapeEmissionFrame.PrefixOf, its own dynamic slot in the
                // pool) at its own authored pose, without its fold or its group's chain: a domain-bearing shape's
                // slot carries only its parent's delta frame (its geometry sits wherever the fold carries it), and a
                // grouped member rides its group's instance — either would re-emit the reference at the wrong place.
                var reference = shapes[referenceIndex];

                if (reference.Profile?.Kind == SdfPrismProfileKind.Path) {
                    errors.Add(item: new(Message: "a trim cannot reference a Path profile; author the band as its own path.", Path: $"{trimPath}.shape"));
                }

                if (reference.Domain is { Count: > 0 }) {
                    errors.Add(item: new(Message: $"reference '{trim.Shape}' carries domain operators, whose fold images a trim's copy of it could not follow.", Path: $"{trimPath}.shape"));
                }
                if ((reference.Group ?? 0) != 0) {
                    errors.Add(item: new(Message: $"reference '{trim.Shape}' is a grouped shape (group {reference.Group}), whose group chain a trim's copy of it could not follow.", Path: $"{trimPath}.shape"));
                }
            }
            if (!float.IsFinite(f: trim.Width) || (trim.Width <= 0f)) {
                errors.Add(item: new(Message: "width must be finite and positive.", Path: $"{trimPath}.width"));
            }
            if (!float.IsFinite(f: trim.Inset) || (trim.Inset < 0f) || (trim.Inset > ShapeTrimDocument.MaxInset)) {
                errors.Add(item: new(Message: $"inset must be finite and in [0, {ShapeTrimDocument.MaxInset}].", Path: $"{trimPath}.inset"));
            }
        }
    }
    // Detail needs no field scope of its own (it packs a flag bit on the shape's own instruction, not a second
    // shape), so it carries none of Panel/Trims' scope-nesting refusals. It IS refused alongside either: both emit a
    // second, independently-composed copy of the shape, and one Detail bit cannot describe two instructions' shading
    // visibility.
    private static void ValidateDetail(ShapeDocument shape, List<DocumentValidationError> errors, ErrorPath path) {
        if (shape.Detail != true) {
            return;
        }

        if (shape.Panel is not null) {
            errors.Add(item: new(Message: "a detail shape cannot also carry a panel; the panel's own copy has no detail visibility of its own.", Path: path));
        }
        if (shape.Trims is { Count: > 0 }) {
            errors.Add(item: new(Message: "a detail shape cannot also carry trims; a trim's own copy has no detail visibility of its own.", Path: path));
        }
    }
    // A face's light is the rectangle a box's front face spans, so only a box carries one, and a fold, which would draw
    // the box many times over, has no one face to light from.
    private static void ValidateLightsAs(ShapeDocument shape, List<DocumentValidationError> errors, ErrorPath path) {
        if (shape.LightsAs is not ShapeLightForm.Face) {
            return;
        }
        if (shape.Type != SdfSolidPrimitive.Box) {
            errors.Add(item: new(Message: $"a face's light is a box's front face; a {shape.Type} has none.", Path: path));
        }
        if (shape.Domain is { Count: > 0 }) {
            errors.Add(item: new(Message: "a folded shape draws many faces, so it cannot light as one.", Path: path));
        }
    }
    private static void ValidateAnimationFacet(CreationDocument document, List<DocumentValidationError> errors, string path, string driver, DocumentVector3 axis, DocumentScalar amplitude, float maxAmplitude, string amplitudeUnit, DocumentScalar? phase, string? wave) {
        if ((document.Drivers ?? []).All(predicate: row => !string.Equals(
            a: row.Name,
            b: driver,
            comparisonType: StringComparison.Ordinal
        ))) {
            errors.Add(item: new(
                Message: $"names no declared driver '{driver}'.",
                Path: $"{path}.driver"
            ));
        }
        if (!VectorFunctions.IsFinite(vector: axis)) {
            errors.Add(item: new(
                Message: "axis is non-finite.",
                Path: $"{path}.axis"
            ));
        } else if (axis.Value == Vector3.Zero) {
            errors.Add(item: new(
                Message: "axis is zero, which names no direction.",
                Path: $"{path}.axis"
            ));
        }
        if (
            (amplitude.Reference is null) &&
            (!float.IsFinite(f: amplitude.Value) ||
            (MathF.Abs(x: amplitude.Value) > maxAmplitude))
        ) {
            errors.Add(item: new(
                Message: $"amplitude {amplitude.Value} is outside ±{maxAmplitude} {amplitudeUnit}.",
                Path: $"{path}.amplitude"
            ));
        }
        if (
            (phase is { Reference: null } offset) &&
            !float.IsFinite(f: offset.Value)
        ) {
            errors.Add(item: new(
                Message: "phase is non-finite.",
                Path: $"{path}.phase"
            ));
        }
        if (!CreationWave.IsEvaluable(wave: wave)) {
            errors.Add(item: new(
                Message: $"wave '{wave}' is not recognized; the waveforms are '{CreationWave.Sine}', '{CreationWave.HalfSine}', '{CreationWave.Linear}', '{CreationWave.Constant}', and '{CreationWave.CurvePrefix}<row>'.",
                Path: $"{path}.wave"
            ));
        }
    }
    // A repeat reads each copy only inside its own cell: the slice of the subject past an interior cell wall is missing
    // from the render's field, while contact holds every copy whole (SdfDomainExpansion). A subject whose box crosses an
    // interior wall would draw every copy cut there, so it is refused. An axis of one cell clamps every point to that
    // cell and cuts nothing. Naming the subject's own position as the origin centres the cells on it.
    private static void ValidateRepeatCell(ShapeDocument shape, List<DocumentValidationError> errors, ErrorPath path) {
        if ((shape.Domain is not [ShapeDomainOp.Repeat { IsUnbounded: false }]) ||
            (CreationStampEmitter.ShapeSubjectStampBox(shape: shape, transform: CreationFrame) is not { } box) ||
            (ShapeDomainOps.ToDomainOps(domain: shape.Domain, subject: shape.Position) is not [SdfDomainOp.Repeat folded])) {
            return;
        }

        var centre = SdfDomainOps.CentreOf(repeat: folded);
        var half = (0.5f * SdfDerivedLanes.RepeatSpacing(spacing: folded.Spacing));

        for (var axis = 0; (axis < 3); axis++) {
            if (folded.Start[axis] == folded.Stop[axis]) { continue; }

            var (wallLow, wallHigh) = ((centre[axis] - half[axis]), (centre[axis] + half[axis]));
            var slack = (RepeatWallSlack * half[axis]);

            if ((box.Low[axis] < (wallLow - slack)) || (box.High[axis] > (wallHigh + slack))) {
                errors.Add(item: new(
                    Message: $"the shape reaches {box.Low[axis]:0.####} to {box.High[axis]:0.####} along {"XYZ"[axis]}, past its cell's walls at {wallLow:0.####} and {wallHigh:0.####}, so every copy is cut where an inner wall crosses it; name the shape's position as the origin, or widen the spacing.",
                    Path: path
                ));
            }
        }
    }
    // The creation's own frame, in which a shape's domain folds act.
    private static readonly CreationStampTransform CreationFrame = new(Origin: Vector3.Zero, Rotation: Quaternion.Identity, Scale: 1f, ReflectionNormal: null);
    // The share of half a cell a shape's box may pass its cell's wall by: the box and the wall are both rounded floats.
    private const float RepeatWallSlack = 1.0e-4f;
    // A NaN/infinite param, or a wallpaper group SdfProgram would refuse, would reach the builder's own guards at
    // emission, past the point an author could see why, so it is refused here. Range clamps (spacing floors, limits,
    // the polar axis and wallpaper plane fallbacks) are Normalize's; only what Normalize cannot repair is refused.
    private static void ValidateDomain(IReadOnlyList<ShapeDomainOp>? domain, List<DocumentValidationError> errors, ErrorPath path) {
        if (domain is not { Count: > 0 } ops) {
            return;
        }

        if (ops.Count > ShapeDocument.MaxDomainOps) {
            errors.Add(item: new(
                Message: $"{ops.Count} entries exceeds the {ShapeDocument.MaxDomainOps}-op domain list.",
                Path: path
            ));
        }

        for (var i = 0; (i < ops.Count); i++) {
            var opPath = $"{path}[{i}]";

            switch (ops[i]) {
                case ShapeDomainOp.Symmetry symmetry: {
                        if (!VectorFunctions.IsFinite(vector: symmetry.Normal)) {
                            errors.Add(item: new(
                                Message: "normal is non-finite.",
                                Path: $"{opPath}.normal"
                            ));
                        }
                        if (
                            (symmetry.Offset is { } offset) &&
                            !float.IsFinite(f: offset)
                        ) {
                            errors.Add(item: new(
                                Message: "offset is non-finite.",
                                Path: $"{opPath}.offset"
                            ));
                        }

                        break;
                    }
                case ShapeDomainOp.Repeat repeat: {
                        if (!VectorFunctions.IsFinite(vector: repeat.Spacing)) {
                            errors.Add(item: new(
                                Message: "spacing is non-finite.",
                                Path: $"{opPath}.spacing"
                            ));
                        }
                        if (!SdfRepeatRange.IsValid(repeat.Start?.Value ?? SdfRepeatRange.OpenStart, repeat.Stop?.Value ?? SdfRepeatRange.OpenStop)) {
                            errors.Add(item: new(
                                Message: $"start and stop must be ordered whole cell indices in [{-SdfRepeatRange.OpenEnd}, {SdfRepeatRange.OpenEnd}].",
                                Path: opPath
                            ));
                        }
                        if (
                            (repeat.Origin is { } origin) &&
                            !VectorFunctions.IsFinite(vector: origin)
                        ) {
                            errors.Add(item: new(
                                Message: "origin is non-finite.",
                                Path: $"{opPath}.origin"
                            ));
                        }

                        break;
                    }
                case ShapeDomainOp.Polar polar: {
                        if (
                            (polar.Axis is { } axis) &&
                            !Enum.IsDefined(value: axis)
                        ) {
                            errors.Add(item: new(
                                Message: $"axis '{axis}' is not recognized.",
                                Path: $"{opPath}.axis"
                            ));
                        }
                        // The polar fold's reflections reach the dihedral groups up to this many sectors.
                        if (polar.Count > SdfProgramBuilder.MaxPolarSectors) {
                            errors.Add(item: new(
                                Message: $"count {polar.Count} exceeds the {SdfProgramBuilder.MaxPolarSectors} sectors the polar fold reaches.",
                                Path: $"{opPath}.count"
                            ));
                        }
                        if (
                            (polar.Origin is { } origin) &&
                            !VectorFunctions.IsFinite(vector: origin)
                        ) {
                            errors.Add(item: new(
                                Message: "origin is non-finite.",
                                Path: $"{opPath}.origin"
                            ));
                        }

                        break;
                    }
                case ShapeDomainOp.Wallpaper wallpaper: {
                        foreach (var (member, message) in wallpaper.Refusals()) {
                            errors.Add(item: new(
                                Message: message,
                                Path: $"{opPath}.{member}"
                            ));
                        }

                        break;
                    }
                case ShapeDomainOp.Jitter jitter: {
                        if (!VectorFunctions.IsFinite(vector: jitter.Spacing)) {
                            errors.Add(item: new(
                                Message: "spacing is non-finite.",
                                Path: $"{opPath}.spacing"
                            ));
                        }
                        // The builder's own containment rule, read against the clamped spacing it packs.
                        var least = MathF.Min(x: MathF.Max(x: MathF.Abs(x: jitter.Spacing.X), y: 0.001f), y: MathF.Min(x: MathF.Max(x: MathF.Abs(x: jitter.Spacing.Y), y: 0.001f), y: MathF.Max(x: MathF.Abs(x: jitter.Spacing.Z), y: 0.001f)));

                        if (!float.IsFinite(f: jitter.Amount) || (MathF.Abs(x: jitter.Amount) >= least)) {
                            errors.Add(item: new(
                                Message: $"amount must be finite and under the least spacing ({least}), or a copy crosses its cell wall.",
                                Path: $"{opPath}.amount"
                            ));
                        }
                        if ((jitter.Tumble is { } tumble) && (!float.IsFinite(f: tumble) || (tumble < 0f) || (tumble > 1f))) {
                            errors.Add(item: new(
                                Message: "tumble must be a finite share of a half turn in [0, 1].",
                                Path: $"{opPath}.tumble"
                            ));
                        }
                        if ((jitter.MaterialVariants is { } variants) && (variants < 0)) {
                            errors.Add(item: new(
                                Message: "materialVariants must be at least zero.",
                                Path: $"{opPath}.materialVariants"
                            ));
                        }
                        if ((jitter.Flavor is { } flavor) && !Enum.IsDefined(value: flavor)) {
                            errors.Add(item: new(
                                Message: $"flavor '{flavor}' is not recognized.",
                                Path: $"{opPath}.flavor"
                            ));
                        }
                        if ((jitter.Origin is { } origin) && !VectorFunctions.IsFinite(vector: origin)) {
                            errors.Add(item: new(
                                Message: "origin is non-finite.",
                                Path: $"{opPath}.origin"
                            ));
                        }
                        if (jitter.Limit is { } jitterLimit) {
                            if (!VectorFunctions.IsFinite(vector: jitterLimit)) {
                                errors.Add(item: new(
                                    Message: "limit is non-finite.",
                                    Path: $"{opPath}.limit"
                                ));
                            } else if (
                                (jitterLimit.X < 0f) || (jitterLimit.Y < 0f) || (jitterLimit.Z < 0f) ||
                                (jitterLimit.X != MathF.Truncate(x: jitterLimit.X)) ||
                                (jitterLimit.Y != MathF.Truncate(x: jitterLimit.Y)) ||
                                (jitterLimit.Z != MathF.Truncate(x: jitterLimit.Z)) ||
                                (jitterLimit.X > 1024f) || (jitterLimit.Y > 1024f) || (jitterLimit.Z > 1024f)
                            ) {
                                errors.Add(item: new(
                                    Message: "limit must be finite whole numbers in [0, 1024], or absent for an unbounded lattice.",
                                    Path: $"{opPath}.limit"
                                ));
                            }
                        }

                        break;
                    }
                case ShapeDomainOp.LogSphere logSphere: {
                        if (!float.IsFinite(f: logSphere.ShellRatio) || (logSphere.ShellRatio < ShapeDomainOp.LogSphere.MinShellRatio)) {
                            errors.Add(item: new(
                                Message: $"shellRatio must be finite and at least {ShapeDomainOp.LogSphere.MinShellRatio}.",
                                Path: $"{opPath}.shellRatio"
                            ));
                        }
                        if ((logSphere.Twist is { } twist) && !float.IsFinite(f: twist)) {
                            errors.Add(item: new(
                                Message: "twist is non-finite.",
                                Path: $"{opPath}.twist"
                            ));
                        }
                        if ((logSphere.Origin is { } origin) && !VectorFunctions.IsFinite(vector: origin)) {
                            errors.Add(item: new(
                                Message: "origin is non-finite.",
                                Path: $"{opPath}.origin"
                            ));
                        }

                        break;
                    }
            }
        }
    }
    private static void ValidateExtensions(CreationDocument document, List<DocumentValidationError> errors) =>
        DocumentCanonicalizer.ValidateExtensions(
            addError: (path, message) => errors.Add(item: new(
                Message: message,
                Path: path
            )),
            extensions: document.Extensions,
            knownMemberNames: KnownMemberNames
        );
    private static void ValidateFrames(CreationDocument document, List<DocumentValidationError> errors, HashSet<int> shapeIds) {
        if (document.Frames is not { Count: > 0 } frames) {
            return;
        }

        var domainShapeIds = new HashSet<int>();

        foreach (var shape in (document.Shapes ?? [])) {
            if (shape.Domain is { Count: > 0 }) {
                _ = domainShapeIds.Add(item: shape.Id);
            }
        }

        for (var i = 0; (i < frames.Count); i++) {
            var frame = frames[i];

            if (frame.Name is not { Length: > 0 }) {
                errors.Add(item: new(
                    Message: "a frame must be named.",
                    Path: $"frames[{i}].name"
                ));
            }

            var seenShapeIds = new HashSet<int>();

            for (var j = 0; (j < (frame.Transforms?.Count ?? 0)); j++) {
                var transform = frame.Transforms![j];

                // Unlike a chain/camera/face's stale reference (self-healed by dropping — the post-edit-deletion
                // case), a frame transform for a shape that no longer exists is unrecoverable captured animation
                // data: there is no "current pose" to fall back to, so this rejects rather than silently vanishing.
                if (!shapeIds.Contains(item: transform.Id)) {
                    errors.Add(item: new(
                        Path: $"frames[{i}].transforms[{j}].id",
                        Message: $"references missing shape id {transform.Id}."
                    ));
                }
                // A domain-bearing shape rides its own slot with its parent's rigid delta (or the identity), never a
                // frame's captured pose — the same reason a frame is refused beside an animated facet.
                if (domainShapeIds.Contains(item: transform.Id)) {
                    errors.Add(item: new(
                        Path: $"frames[{i}].transforms[{j}].id",
                        Message: $"shape id {transform.Id} carries domain operators, so its frame pose is never read."
                    ));
                }
                if (!seenShapeIds.Add(item: transform.Id)) {
                    errors.Add(item: new(
                        Path: $"frames[{i}].transforms[{j}].id",
                        Message: $"duplicate transform for shape id {transform.Id}."
                    ));
                }
                if (!VectorFunctions.IsFinite(vector: transform.Position)) {
                    errors.Add(item: new(
                        Message: "position is non-finite.",
                        Path: $"frames[{i}].transforms[{j}].position"
                    ));
                }
                ValidateRotation(
                    errors: errors,
                    path: $"frames[{i}].transforms[{j}].rotation",
                    rotation: transform.Rotation
                );
            }
        }
    }

    /// <summary>Validates surface materials and their optional shape-parented paints.</summary>
    /// <param name="palette">The material entries.</param>
    /// <param name="shapes">Available paint parents; empty for a field surface.</param>
    /// <param name="errors">Receives validation errors.</param>
    public static void ValidatePalette(IReadOnlyList<PaletteEntryDocument> palette, IReadOnlyList<ShapeDocument> shapes, List<DocumentValidationError> errors) {
        if (palette.Count == 0) {
            return;
        }

        if (palette.Count > CreationDocument.PaletteSize) {
            errors.Add(item: new(
                Path: "palette",
                Message: $"{palette.Count} entries exceeds the {CreationDocument.PaletteSize}-slot palette."
            ));
        }

        var lookup = new CreationShapeLookup(shapes: shapes);

        for (var i = 0; (i < palette.Count); i++) {
            var entry = palette[i];

            if (
                !HexColor.TryParse(
                    color: out _,
                    value: entry.Color
                ) &&
                !DocumentIdentifier.IsCellReference(value: entry.Color)
            ) {
                errors.Add(item: new(
                    Message: "color must be #RRGGBB or a state.<row>[.<key>] binding.",
                    Path: $"palette[{i}].color"
                ));
            }
            if (
                (entry.Emissive is { } emissive) &&
                (!float.IsFinite(f: emissive) || (emissive < 0f))
            ) {
                errors.Add(item: new(
                    Message: "emissive must be finite and non-negative, a luminance in nits.",
                    Path: $"palette[{i}].emissive"
                ));
            }
            if (
                (entry.Specular is { } specular) &&
                !float.IsFinite(f: specular)
            ) {
                errors.Add(item: new(
                    Message: "specular is non-finite.",
                    Path: $"palette[{i}].specular"
                ));
            }
            // The four unit-range lanes: SdfMaterial (AddMaterial's RequireUnitRange) refuses a value outside [0, 1]
            // with a throw at emission, which a document door must never let a shipped creation reach.
            ValidateUnitRange(value: entry.Roughness, name: "roughness", errors: errors, path: $"palette[{i}].roughness");
            ValidateUnitRange(value: entry.Sheen, name: "sheen", errors: errors, path: $"palette[{i}].sheen");
            ValidateUnitRange(value: entry.Metal, name: "metal", errors: errors, path: $"palette[{i}].metal");
            ValidateUnitRange(value: entry.Coat, name: "coat", errors: errors, path: $"palette[{i}].coat");
            if (entry.Glass is { } glass) {
                if (!float.IsFinite(f: glass.Depth) || (glass.Depth <= 0f)) {
                    errors.Add(item: new(Message: "glass depth must be finite and positive: the thickness over which light takes on the slot's color.", Path: $"palette[{i}].glass.depth"));
                }
                if ((glass.Ior is { } ior) && (!float.IsFinite(f: ior) || (ior < SdfGlass.MinIor) || (ior > SdfGlass.MaxIor))) {
                    errors.Add(item: new(Message: $"glass ior must be finite and in [{SdfGlass.MinIor}, {SdfGlass.MaxIor}].", Path: $"palette[{i}].glass.ior"));
                }
                if ((glass.Scatter is { } scatter) && !HexColor.TryParse(color: out _, value: scatter) && !DocumentIdentifier.IsCellReference(value: scatter)) {
                    errors.Add(item: new(Message: "glass scatter requires #RRGGBB or a state binding.", Path: $"palette[{i}].glass.scatter"));
                }
                if ((glass.Scattering is { } scattering) && (!float.IsFinite(f: scattering) || (scattering < 0f))) {
                    errors.Add(item: new(Message: "glass scattering must be finite and non-negative: how much of the medium's own light fills each unit through it.", Path: $"palette[{i}].glass.scattering"));
                }
                if ((glass.ShadowDensity is { } shadowDensity) && (!float.IsFinite(f: shadowDensity) || (shadowDensity < 0f))) {
                    errors.Add(item: new(Message: "glass shadowDensity must be finite and non-negative: shadow extinction per creation unit.", Path: $"palette[{i}].glass.shadowDensity"));
                }
                if ((glass.CastsColor is { } castsColor) && (!float.IsFinite(f: castsColor) || (castsColor < 0f))) {
                    errors.Add(item: new(Message: "glass castsColor must be finite and non-negative: how much of the glass's colour the light it passes carries.", Path: $"palette[{i}].glass.castsColor"));
                }
                if (glass.Contact is { } contact) {
                    if (!float.IsFinite(f: contact.Reach) || (contact.Reach <= 0f) || (contact.Reach > SdfGlass.MaxContactReach)) {
                        errors.Add(item: new(Message: $"glass contact reach must be positive and at most {SdfGlass.MaxContactReach}.", Path: $"palette[{i}].glass.contact.reach"));
                    }
                    ValidateUnitRange(value: contact.Coverage, name: "glass contact coverage", errors: errors, path: $"palette[{i}].glass.contact.coverage");
                    if (entry.Flow?.Surface is null) {
                        errors.Add(item: new(Message: "a glass contact reveals the slot's flow surface: the slot needs a flow naming one.", Path: $"palette[{i}].glass.contact"));
                    }
                }
            }
            ValidatePaletteShading(
                entry: entry,
                errors: errors,
                index: i
            );
            ValidatePaletteLayers(
                entry: entry,
                errors: errors,
                index: i,
                lookup: lookup,
                shapes: shapes
            );
        }
    }

    private static void ValidateUnitRange(float? value, string name, List<DocumentValidationError> errors, string path) {
        if (value is not { } authored) {
            return;
        }
        if (!float.IsFinite(f: authored)) {
            errors.Add(item: new(
                Message: $"{name} is non-finite.",
                Path: path
            ));
        } else if ((authored < 0f) || (authored > 1f)) {
            errors.Add(item: new(
                Message: $"{name} must be in [0, 1].",
                Path: path
            ));
        }
    }
    // The part compiler is the one place a part becomes shapes; validation reports what it refuses.
    private static void ValidateParts(CreationDocument document, List<DocumentValidationError> errors) {
        if (document.Parts is not { Count: > 0 }) {
            return;
        }

        _ = CreationPartCompiler.Resolve(document: document, refuse: (path, message) => errors.Add(item: new(Message: message, Path: path)));
    }
    // The declared sounds: unique names, a finite level/radius, and the INLINE puck.synthesizer-patch.v1 patch validated through
    // the synth family's OWN canonicalizer (the one pipeline — never a re-implementation), its violations re-pathed
    // under this creation. A sound naming a missing shape is NOT a failure — Normalize drops it (the faces rule).
    private static void ValidateSounds(CreationDocument document, List<DocumentValidationError> errors) {
        if (document.Behavior?.Sounds is not { Count: > 0 } sounds) {
            return;
        }

        var soundNames = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);

        for (var i = 0; (i < sounds.Count); i++) {
            var sound = sounds[i];
            var name = ((sound.Name is { Length: > 0 } soundName)
                ? soundName
                : "sound"
            );

            if (!soundNames.Add(item: name)) {
                errors.Add(item: new(
                    Message: $"sound name '{name}' collides with another sound.",
                    Path: $"behavior.sounds[{i}].name"
                ));
            }

            if (
                (sound.Level is { } level) &&
                (!float.IsFinite(f: level) || (level < 0f) || (level > CreationSoundDocument.MaxLevel))
            ) {
                errors.Add(item: new(
                    Message: $"level {level} is outside [0, {CreationSoundDocument.MaxLevel}].",
                    Path: $"behavior.sounds[{i}].level"
                ));
            }

            if (
                (sound.Radius is { } radius) &&
                (!float.IsFinite(f: radius) || (radius <= 0f))
            ) {
                errors.Add(item: new(
                    Message: "radius must be finite and positive.",
                    Path: $"behavior.sounds[{i}].radius"
                ));
            }

            if (sound.Patch is null) {
                errors.Add(item: new(
                    Message: "a sound requires an inline puck.synthesizer-patch.v1 patch.",
                    Path: $"behavior.sounds[{i}].patch"
                ));

                continue;
            }

            foreach (var violation in SynthPatchCanonicalizer.Validate(document: sound.Patch)) {
                errors.Add(item: new(
                    Path: $"behavior.sounds[{i}].patch.{violation.Path}",
                    Message: violation.Message
                ));
            }
        }
    }
    private static void ValidateTextRuns(CreationDocument document, List<DocumentValidationError> errors) {
        if (document.TextRuns is not { Count: > 0 } runs) {
            return;
        }

        for (var i = 0; (i < runs.Count); i++) {
            var run = runs[i];

            if (ReportsAbsentMembers(
                errors: errors,
                members: [("text", run.Text), ("position", run.Position), ("rotation", run.Rotation)],
                noun: "text run",
                path: $"textRuns[{i}]",
                subject: $"text run {i}"
            )) {
                continue;
            }

            if (
                (run.ShapeId is { } shapeId) &&
                ((document.Shapes ?? []).All(predicate: shape => (shape.Id != shapeId)))
            ) {
                errors.Add(item: new(
                    Message: $"names no shape with id {shapeId}.",
                    Path: $"textRuns[{i}].shapeId"
                ));
            }

            if (!VectorFunctions.IsFinite(vector: run.Position)) {
                errors.Add(item: new(
                    Message: "position is non-finite.",
                    Path: $"textRuns[{i}].position"
                ));
            }
            ValidateRotation(
                errors: errors,
                path: $"textRuns[{i}].rotation",
                rotation: run.Rotation
            );
            if (!float.IsFinite(f: run.EmHeight)) {
                errors.Add(item: new(
                    Message: "emHeight is non-finite.",
                    Path: $"textRuns[{i}].emHeight"
                ));
            }
            if (
                (run.Depth is { } depth) &&
                !float.IsFinite(f: depth)
            ) {
                errors.Add(item: new(
                    Message: "depth is non-finite.",
                    Path: $"textRuns[{i}].depth"
                ));
            }
            if (
                (run.MaxWidth is { } maxWidth) &&
                !float.IsFinite(f: maxWidth)
            ) {
                errors.Add(item: new(
                    Message: "maxWidth is non-finite.",
                    Path: $"textRuns[{i}].maxWidth"
                ));
            }
            if (
                (run.Tracking is { } tracking) &&
                !float.IsFinite(f: tracking)
            ) {
                errors.Add(item: new(
                    Message: "tracking is non-finite.",
                    Path: $"textRuns[{i}].tracking"
                ));
            }
            if (
                (run.LineSpacing is { } lineSpacing) &&
                !float.IsFinite(f: lineSpacing)
            ) {
                errors.Add(item: new(
                    Message: "lineSpacing is non-finite.",
                    Path: $"textRuns[{i}].lineSpacing"
                ));
            }
            if (TextRunDocument.AnchorOf(anchor: run.Anchor) is null) {
                errors.Add(item: new(
                    Message: $"anchor '{run.Anchor}' names no line of a text block; write one of {string.Join(separator: ", ", values: TextRunDocument.AnchorNames)}.",
                    Path: $"textRuns[{i}].anchor"
                ));
            }
        }
    }

    /// <summary>THE full pipeline: validates schema + structural invariants (throwing on either), normalizes the
    /// self-heal, then serializes to canonical UTF-8 bytes and hashes them through
    /// <see cref="DocumentCanonicalizer.Canonicalize"/>. Two calls against value-equal input documents always produce
    /// byte-identical bytes and therefore the same hash — cite THIS guarantee wherever a creation's identity is
    /// pinned (the world placement row's inline-canonical hash).</summary>
    /// <param name="document">The document to canonicalize.</param>
    /// <param name="source">An optional source label (a file path or save handle) for a validation-failure message.</param>
    /// <param name="onto">The base <paramref name="document"/> attaches to, which it is validated composed onto
    /// (<see cref="Validate"/>), or <see langword="null"/> for a creation that
    /// attaches to none. Its canonical bytes and hash are its own either way: the base only judges it.</param>
    /// <returns>The validated, normalized document plus its canonical bytes and hash.</returns>
    /// <exception cref="DocumentValidationException">The document declares an absent/foreign schema, or fails a
    /// structural invariant, alone or composed onto <paramref name="onto"/>.</exception>
    public static CanonicalDocument<CreationDocument> Canonicalize(CreationDocument document, string? source = null, CreationDocument? onto = null) {
        DocumentCanonicalizer.ThrowIfInvalid(
            errors: Validate(document: document, onto: onto),
            source: source
        );

        return DocumentCanonicalizer.Canonicalize(document: Normalize(document: document), options: CreationJsonContext.Document.Options);
    }
    /// <summary>Canonicalizes an attachment's document without its base: checks only what the attachment can be judged
    /// on alone (its schema and that it carries only attachment members, <see cref="CreationAttachments.ValidateForm"/>),
    /// then normalizes and hashes it as <see cref="Canonicalize"/> does, giving the same bytes and hash. What reaches
    /// into the base (a parent, a driver, a palette slot) is judged composed onto it, by
    /// <see cref="Validate"/>, which a caller that holds the base runs.</summary>
    /// <param name="document">The attachment's document.</param>
    /// <param name="source">An optional source label for a validation-failure message.</param>
    /// <returns>The normalized document plus its canonical bytes and hash.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    /// <exception cref="DocumentValidationException">The document declares an absent or foreign schema, or carries a
    /// member only a base carries.</exception>
    public static CanonicalDocument<CreationDocument> CanonicalizeAttachment(CreationDocument document, string? source = null) {
        ArgumentNullException.ThrowIfNull(argument: document);

        var errors = new List<DocumentValidationError>();

        if (DocumentCanonicalizer.SchemaViolationMessage(declared: document.Schema, recognized: CreationDocument.CurrentSchema) is { } schemaViolation) {
            errors.Add(item: new(Message: schemaViolation, Path: "schema"));
        } else {
            CreationAttachments.ValidateForm(document: document, errors: errors);
        }
        DocumentCanonicalizer.ThrowIfInvalid(errors: errors, source: source);

        return DocumentCanonicalizer.Canonicalize(document: Normalize(document: document), options: CreationJsonContext.Document.Options);
    }

    // Absent stays absent so a creation authored without domain ops keeps its canonical bytes and hash; a present
    // list is clamped to what each op's own SdfProgramBuilder method accepts (mirroring NormalizeWallpaper's old
    // clamp-in-full posture) and every optional member is written out in full.
    private static List<ShapeDomainOp>? NormalizeDomain(IReadOnlyList<ShapeDomainOp>? domain) {
        if (domain is not { Count: > 0 } source) {
            return null;
        }

        var normalized = new List<ShapeDomainOp>(capacity: source.Count);

        foreach (var op in source) {
            normalized.Add(item: NormalizeDomainOp(op: op));
        }

        return normalized;
    }
    // Absent stays absent through all three animation lists, so a creation authored without them keeps its canonical
    // bytes and hash; a present list writes every optional member out in full with a unit axis, the form the client's
    // per-frame composition reads without re-deciding anything.
    private static List<CreationDriverDocument>? NormalizeDrivers(IReadOnlyList<CreationDriverDocument>? drivers) {
        if (drivers is not { Count: > 0 } source) {
            return null;
        }

        var normalized = new List<CreationDriverDocument>(capacity: source.Count);

        foreach (var driver in source) {
            normalized.Add(item: driver with {
                Cadence = ((driver.Cadence.Reference is not null)
                ? driver.Cadence
                : Math.Clamp(
                value: (float.IsFinite(f: driver.Cadence.Value)
                ? driver.Cadence.Value
                : 0f),
                max: CreationDriverDocument.MaxCadence,
                min: -CreationDriverDocument.MaxCadence
            )),
                When = ((driver.When is { Count: > 0 } gate)
                ? [.. gate]
                : [CreationDriverDocument.WhenAlways]),
            });
        }

        return normalized;
    }
    // Absent stays absent so a creation authored without effectors keeps its canonical bytes and hash; a present list
    // writes the gate and the weight out in full and normalizes a surface probe's direction to a unit vector, so the
    // per-frame solve reads a settled form.
    private static List<CreationEffectorDocument>? NormalizeEffectors(IReadOnlyList<CreationEffectorDocument>? effectors) {
        if (effectors is not { Count: > 0 } source) {
            return null;
        }

        var normalized = new List<CreationEffectorDocument>(capacity: source.Count);

        foreach (var effector in source) {
            normalized.Add(item: effector with {
                Chain = [.. (effector.Chain ?? [])],
                Target = (effector.Target with {
                    Direction = ((effector.Target.Direction is { } direction)
                    ? ((direction.Reference is not null)
                        ? direction
                        : NormalizeDirection(value: direction.Value))
                    : null),
                }),
                Weight = ((effector.Weight is { Reference: not null } bound)
                ? bound
                : new DocumentScalar(value: Math.Clamp(
                    value: (float.IsFinite(f: (effector.Weight?.Value ?? 1f))
                    ? (effector.Weight?.Value ?? 1f)
                    : 1f),
                    max: 1f,
                    min: 0f
                ))),
                When = ((effector.When is { Count: > 0 } gate)
                ? [.. gate]
                : [CreationDriverDocument.WhenAlways]),
            });
        }

        return normalized;
    }
    private static (DocumentVector3 Axis, DocumentScalar Amplitude, DocumentScalar? Phase, string Wave) NormalizeOscillation(
        DocumentScalar amplitude,
        DocumentVector3 axis,
        float maxAmplitude,
        DocumentScalar? phase,
        string? wave
    ) => (
        Axis: NormalizeDirection(value: axis),
        Amplitude: ((amplitude.Reference is not null)
            ? amplitude
            : NormalizeAmplitude(
                max: maxAmplitude,
                value: amplitude.Value
            )),
        Phase: ((phase is { Reference: not null } boundPhase)
            ? boundPhase
            : ((NormalizePhase(value: phase?.Value) is { } literalPhase)
                ? new DocumentScalar(value: literalPhase)
                : null)),
        Wave: (wave ?? CreationWave.Sine)
    );
    private static List<T>? NormalizeOscillations<T>(
        IReadOnlyList<T>? source,
        float maxAmplitude,
        Func<T, (DocumentVector3 Axis, DocumentScalar Amplitude, DocumentScalar? Phase, string? Wave)> unpack,
        Func<T, DocumentVector3, DocumentScalar, DocumentScalar?, string, T> transform
    ) {
        if (source is not { Count: > 0 }) {
            return null;
        }

        var normalized = new List<T>(capacity: source.Count);

        foreach (var item in source) {
            var (inAxis, inAmp, inPhase, inWave) = unpack(item);
            var (axis, amplitude, phase, wave) = NormalizeOscillation(
                amplitude: inAmp,
                axis: inAxis,
                maxAmplitude: maxAmplitude,
                phase: inPhase,
                wave: inWave
            );

            normalized.Add(item: transform(item, axis, amplitude, phase, wave));
        }

        return normalized;
    }
    private static List<ShapeSlideDocument>? NormalizeSlides(IReadOnlyList<ShapeSlideDocument>? slides) =>
        NormalizeOscillations(
            maxAmplitude: ShapeSlideDocument.MaxAmplitude,
            source: slides,
            transform: static (slide, axis, amp, phase, wave) => slide with {
                Amplitude = amp,
                Axis = axis,
                Phase = phase,
                Wave = wave,
            },
            unpack: static slide => (slide.Axis, slide.Amplitude, slide.Phase, slide.Wave)
        );
    private static List<ShapeSwingDocument>? NormalizeSwings(IReadOnlyList<ShapeSwingDocument>? swings) =>
        NormalizeOscillations(
            maxAmplitude: ShapeSwingDocument.MaxAmplitude,
            source: swings,
            transform: static (swing, axis, amp, phase, wave) => swing with {
                Amplitude = amp,
                Axis = axis,
                Phase = phase,
                Wave = wave,
            },
            unpack: static swing => (swing.Axis, swing.Amplitude, swing.Phase, swing.Wave)
        );
    private static float NormalizeAmplitude(float value, float max) =>
        Math.Clamp(
            value: (float.IsFinite(f: value)
            ? value
            : 0f),
            max: max,
            min: -max
        );
    private static float NormalizePhase(float? value) => (float.IsFinite(f: (value ?? 0f))
        ? (value ?? 0f)
        : 0f
    );
    private static ShapeDomainOp NormalizeDomainOp(ShapeDomainOp op) {
        return op switch {
            ShapeDomainOp.Symmetry symmetry => new ShapeDomainOp.Symmetry(
                Normal: NormalizeDirection(value: symmetry.Normal),
                Offset: (float.IsFinite(f: (symmetry.Offset ?? 0f))
                ? (symmetry.Offset ?? 0f)
                : 0f)
            ),
            ShapeDomainOp.Repeat repeat => new ShapeDomainOp.Repeat(
                Origin: NormalizeOptionalOrigin(value: repeat.Origin),
                Spacing: NormalizeSpacing(value: repeat.Spacing),
                Start: repeat.Start,
                Stop: repeat.Stop
            ),
            ShapeDomainOp.Polar polar => new ShapeDomainOp.Polar(
                Axis: (Enum.IsDefined(value: (polar.Axis ?? SdfAxis.Y))
                ? (polar.Axis ?? SdfAxis.Y)
                : SdfAxis.Y),
                Count: Math.Clamp(value: polar.Count, min: 1, max: SdfProgramBuilder.MaxPolarSectors),
                MaterialStride: Math.Max(val1: (polar.MaterialStride ?? 0), val2: 0),
                Mirror: (polar.Mirror ?? false),
                Origin: NormalizeOptionalOrigin(value: polar.Origin)
            ),
            ShapeDomainOp.Wallpaper wallpaper => new ShapeDomainOp.Wallpaper(
                Cell: new Vector2(
                    x: Math.Max(val1: wallpaper.Cell.X, val2: 0.001f),
                    y: Math.Max(val1: wallpaper.Cell.Y, val2: 0.001f)
                ),
                Group: wallpaper.Group,
                Limit: new Vector2(
                    x: Math.Max(val1: (wallpaper.Limit?.X ?? SdfWallpaperFold.UnboundedLimit), val2: 0f),
                    y: Math.Max(val1: (wallpaper.Limit?.Y ?? SdfWallpaperFold.UnboundedLimit), val2: 0f)
                ),
                MaterialStride: Math.Max(val1: (wallpaper.MaterialStride ?? 0), val2: 0),
                Plane: (Enum.IsDefined(value: (wallpaper.Plane ?? SdfPlane.XZ))
                ? (wallpaper.Plane ?? SdfPlane.XZ)
                : SdfPlane.XZ)
            ),
            ShapeDomainOp.Jitter jitter => new ShapeDomainOp.Jitter(
                Amount: (float.IsFinite(f: jitter.Amount) ? MathF.Abs(x: jitter.Amount) : 0f),
                Flavor: (Enum.IsDefined(value: (jitter.Flavor ?? SdfNoiseFlavor.White)) ? (jitter.Flavor ?? SdfNoiseFlavor.White) : SdfNoiseFlavor.White),
                Limit: ((jitter.Limit is { } jitterLimit)
                    ? new Vector3(
                        x: Math.Clamp(value: (float.IsFinite(f: jitterLimit.X) ? MathF.Truncate(x: jitterLimit.X) : 0f), min: 0f, max: 1024f),
                        y: Math.Clamp(value: (float.IsFinite(f: jitterLimit.Y) ? MathF.Truncate(x: jitterLimit.Y) : 0f), min: 0f, max: 1024f),
                        z: Math.Clamp(value: (float.IsFinite(f: jitterLimit.Z) ? MathF.Truncate(x: jitterLimit.Z) : 0f), min: 0f, max: 1024f)
                    )
                    : null),
                MaterialVariants: Math.Max(val1: (jitter.MaterialVariants ?? 0), val2: 0),
                Origin: NormalizeOptionalOrigin(value: jitter.Origin),
                Seed: (jitter.Seed ?? 0u),
                Spacing: NormalizeSpacing(value: jitter.Spacing),
                Tumble: Math.Clamp(value: (float.IsFinite(f: (jitter.Tumble ?? 0f)) ? (jitter.Tumble ?? 0f) : 0f), min: 0f, max: 1f)
            ),
            ShapeDomainOp.LogSphere logSphere => new ShapeDomainOp.LogSphere(
                Origin: NormalizeOptionalOrigin(value: logSphere.Origin),
                ShellRatio: (float.IsFinite(f: logSphere.ShellRatio) ? MathF.Max(x: logSphere.ShellRatio, y: ShapeDomainOp.LogSphere.MinShellRatio) : ShapeDomainOp.LogSphere.MinShellRatio),
                Twist: (float.IsFinite(f: (logSphere.Twist ?? 0f)) ? (logSphere.Twist ?? 0f) : 0f)
            ),
            _ => op,
        };
    }
    // A polar domain's positional material recolor adds sector·stride to the shape's base material id BEFORE the
    // material load, so the palette must already hold every id the recolor reaches — an uncovered reach reads past
    // the packed material table on the GPU (or into a neighbouring creation's palette).
    private static void ValidatePolarStride(CreationDocument document, List<DocumentValidationError> errors) {
        var paletteCount = Math.Clamp(
            value: (document.Palette?.Count ?? 1),
            max: CreationDocument.PaletteSize,
            min: 1
        );

        for (var index = 0; (index < (document.Shapes?.Count ?? 0)); index++) {
            var shape = document.Shapes![index];

            foreach (var op in (shape.Domain ?? [])) {
                if (op is not ShapeDomainOp.Polar { MaterialStride: > 0 } polar) {
                    continue;
                }

                var reach = ((shape.Material ?? 0) + (polar.MaterialStride.Value * Math.Max(
                    val1: (polar.Count - 1),
                    val2: 0
                )));

                if (reach >= paletteCount) {
                    errors.Add(item: new(
                        Message: $"the polar material recolor reaches palette slot {reach}, past the {paletteCount}-entry palette — add the entries the stride reaches, or lower the stride/count.",
                        Path: $"shapes[{index}].domain"
                    ));
                }
            }
        }
    }
    // The step-factor door: normalization clamps each parameter into its own range, but the derived march cost is a
    // product of all of them, so an over-budget combination is refused by name (never silently reshaped) — the whole
    // program's march divides its steps by this factor.
    private static void ValidateNoise(CreationDocument document, List<DocumentValidationError> errors) {
        if (document.Noise is not { } noise) {
            return;
        }

        if (
            !float.IsFinite(f: noise.Frequency) ||
            (noise.Frequency <= 0f) ||
            (noise.Frequency > CreationNoiseDocument.MaxFrequency)
        ) {
            errors.Add(item: new(
                Message: $"frequency must be finite in (0, {CreationNoiseDocument.MaxFrequency}]; got {noise.Frequency}.",
                Path: "noise.frequency"
            ));
        }

        if (
            !float.IsFinite(f: noise.Amplitude) ||
            (noise.Amplitude <= 0f) ||
            (noise.Amplitude > CreationNoiseDocument.MaxAmplitude)
        ) {
            errors.Add(item: new(
                Message: $"amplitude must be finite in (0, {CreationNoiseDocument.MaxAmplitude}]; got {noise.Amplitude}.",
                Path: "noise.amplitude"
            ));
        }

        if ((noise.Octaves is { } octaves) && ((octaves < 1) || (octaves > SdfProgramBuilder.MaxNoiseOctaves))) {
            errors.Add(item: new(
                Message: $"octaves must be in 1..{SdfProgramBuilder.MaxNoiseOctaves}; got {octaves}.",
                Path: "noise.octaves"
            ));
        }

        if ((noise.Gain is { } gain) && (!float.IsFinite(f: gain) || (gain < CreationNoiseDocument.MinGain) || (gain > CreationNoiseDocument.MaxGain))) {
            errors.Add(item: new(
                Message: $"gain must be finite in [{CreationNoiseDocument.MinGain}, {CreationNoiseDocument.MaxGain}]; got {gain}.",
                Path: "noise.gain"
            ));
        }

        if ((noise.Lacunarity is { } lacunarity) && (!float.IsFinite(f: lacunarity) || (lacunarity < CreationNoiseDocument.MinLacunarity) || (lacunarity > CreationNoiseDocument.MaxLacunarity))) {
            errors.Add(item: new(
                Message: $"lacunarity must be finite in [{CreationNoiseDocument.MinLacunarity}, {CreationNoiseDocument.MaxLacunarity}]; got {lacunarity}.",
                Path: "noise.lacunarity"
            ));
        }

        var regionCount = 0;

        for (var index = 0; (index < (noise.Masks?.Count ?? 0)); index++) {
            ValidateReliefMask(errors: errors, mask: noise.Masks![index], path: $"noise.masks[{index}]");
            regionCount += (noise.Masks[index].Shapes?.Count ?? 0);
        }

        if ((noise.Masks?.Count ?? 0) > SdfReliefMask.MaxMasks) {
            errors.Add(item: new DocumentValidationError(Message: $"a relief takes at most {SdfReliefMask.MaxMasks} masks; got {noise.Masks!.Count}.", Path: "noise.masks"));
        }
        if (regionCount > SdfReliefMask.MaxRegions) {
            errors.Add(item: new DocumentValidationError(Message: $"a relief's masks hold at most {SdfReliefMask.MaxRegions} region shapes in all; got {regionCount}.", Path: "noise.masks"));
        }
    }
    // A relief mask's band and region shapes, validated through the door the emitter compiles them by
    // (CreationStampEmitter.ReliefMask): the band through SdfReliefBand, each shape through SdfReliefRegion.Lower, so the
    // two cannot disagree about what a mask may hold. A region is a box, a sphere, an ellipsoid, a superellipsoid, a
    // capsule scaled alike in X and Z or a plane, at a pose; every facet that composes, paints, moves, groups, warps or
    // elongates a shape means nothing for a region, so each is refused by name. A member written at its default (as a
    // shape row's lowering or the canonical form writes it) is absent.
    private static void ValidateReliefMask(CreationReliefMaskDocument mask, string path, List<DocumentValidationError> errors) {
        if (SdfReliefBand.TryOf(band: out _, inside: (mask.Inside ?? 0f), outside: (mask.Outside ?? 1f), start: (mask.Start ?? 0f), width: mask.Fade) is { } refusal) {
            errors.Add(item: new DocumentValidationError(Message: refusal, Path: $"{path}.fade"));
        }
        if (mask.Shapes is not { Count: > 0 } shapes) {
            errors.Add(item: new DocumentValidationError(Message: "a relief mask needs at least one shape: its region is their union.", Path: $"{path}.shapes"));
            return;
        }

        for (var index = 0; (index < shapes.Count); index++) {
            var shape = shapes[index];
            var at = $"{path}.shapes[{index}]";
            var refused = false;

            foreach (var facet in RefusedMaskFacets(shape: shape)) {
                errors.Add(item: new DocumentValidationError(Message: $"a relief mask's shape carries geometry alone; '{facet}' means nothing for a region.", Path: $"{at}.{facet}"));
                refused = true;
            }

            if (refused) { continue; }

            try {
                _ = CreationStampEmitter.ReliefRegion(shape: NormalizeShape(shape: shape));
            } catch (ArgumentException exception) {
                errors.Add(item: new DocumentValidationError(Message: exception.Message, Path: $"{at}.type"));
            }
        }
    }
    // The members a relief mask's region shape may not carry, each named as the document spells it; a member at its
    // default is absent.
    private static IEnumerable<string> RefusedMaskFacets(ShapeDocument shape) {
        if (shape.Material is { } material and not 0) { yield return "material"; }
        if (shape.Blend is { } blend and not SdfBlendOp.Union) { yield return "blend"; }
        if ((shape.Smooth is { } smooth) && ((smooth.Reference is not null) || (smooth.Value != 0f))) { yield return "smooth"; }
        if (shape.Group is { } group and not 0) { yield return "group"; }
        if (shape.Twist is { } twist and not 0f) { yield return "twist"; }
        if (shape.Bend is { } bend and not 0f) { yield return "bend"; }
        if (shape.Onion is { } onion and not 0f) { yield return "onion"; }
        if (shape.Dilate is { } dilate and not 0f) { yield return "dilate"; }
        if (shape.Domain is { Count: > 0 }) { yield return "domain"; }
        if (shape.Swings is { Count: > 0 }) { yield return "swings"; }
        if (shape.Slides is { Count: > 0 }) { yield return "slides"; }
        if (shape.Parent is not null) { yield return "parent"; }
        if (shape.Joint is not null) { yield return "joint"; }
        if (shape.Panel is not null) { yield return "panel"; }
        if (shape.Trims is { Count: > 0 }) { yield return "trims"; }
        if (shape.Detail == true) { yield return "detail"; }
        if (shape.Piece is not null) { yield return "piece"; }
        if (shape.Flare is not null) { yield return "flare"; }
        if (shape.Bumps is { Count: > 0 }) { yield return "bumps"; }
        if (shape.Shear is not null) { yield return "shear"; }
        if (shape.Curve is not null) { yield return "curve"; }
        if (shape.Erode is not null) { yield return "erode"; }
        if (shape.Cells is not null) { yield return "cells"; }
        if (shape.Warp is not null) { yield return "warp"; }
        if (shape.Displace is not null) { yield return "displace"; }
        if (shape.Steps is not null) { yield return "steps"; }
        if (shape.Morph is not null) { yield return "morph"; }
        if ((shape.Elongate is { } elongate) && ((elongate.X != 0f) || (elongate.Y != 0f) || (elongate.Z != 0f))) { yield return "elongate"; }
        if (shape.Profile is not null) { yield return "profile"; }
        if (shape.Lift is { } lift and not SdfLift.Extrude) { yield return "lift"; }
    }
    // An inert facet (zero/non-finite frequency or amplitude after clamping) drops to null so absence and inertness
    // share one spelling; every optional resolves to its documented default so the round-trip is idempotent.
    private static CreationNoiseDocument? NormalizeNoise(CreationNoiseDocument? noise) {
        if (noise is null) {
            return null;
        }

        var frequency = Math.Clamp(
            value: (float.IsFinite(f: noise.Frequency) ? noise.Frequency : 0f),
            max: CreationNoiseDocument.MaxFrequency,
            min: 0f
        );
        var amplitude = Math.Clamp(
            value: (float.IsFinite(f: noise.Amplitude) ? noise.Amplitude : 0f),
            max: CreationNoiseDocument.MaxAmplitude,
            min: 0f
        );

        if ((frequency <= 0f) || (amplitude <= 0f)) {
            return null;
        }

        return new CreationNoiseDocument(
            Amplitude: amplitude,
            Frequency: frequency,
            Gain: Math.Clamp(
                value: (float.IsFinite(f: (noise.Gain ?? 0.5f)) ? (noise.Gain ?? 0.5f) : 0.5f),
                max: CreationNoiseDocument.MaxGain,
                min: CreationNoiseDocument.MinGain
            ),
            Lacunarity: Math.Clamp(
                value: (float.IsFinite(f: (noise.Lacunarity ?? 2f)) ? (noise.Lacunarity ?? 2f) : 2f),
                max: CreationNoiseDocument.MaxLacunarity,
                min: CreationNoiseDocument.MinLacunarity
            ),
            Octaves: Math.Clamp(
                value: (noise.Octaves ?? 4),
                max: SdfProgramBuilder.MaxNoiseOctaves,
                min: 1
            ),
            Seed: (noise.Seed ?? 0u),
            Masks: NormalizeMasks(masks: noise.Masks)
        );
    }
    // A relief's masks in canonical form: each band stored as it snaps to the band's grids (SdfReliefBand), so the
    // document states the band the engine evaluates, and a mask whose two weights are equal, the identity everywhere,
    // omitted. A band that snaps to none is kept as written for validation to refuse by name.
    private static CreationReliefMaskDocument[]? NormalizeMasks(IReadOnlyList<CreationReliefMaskDocument>? masks) {
        if (masks is not { Count: > 0 }) {
            return null;
        }

        var normalized = new List<CreationReliefMaskDocument>(capacity: masks.Count);

        foreach (var mask in masks) {
            var (start, fade, inside, outside) = ((mask.Start ?? 0f), mask.Fade, (mask.Inside ?? 0f), (mask.Outside ?? 1f));

            if (SdfReliefBand.TryOf(band: out var band, inside: inside, outside: outside, start: start, width: fade) is null) {
                if (band.IsIdentity) { continue; }
                (start, fade, inside, outside) = (band.Start, band.Width, band.Inside, band.Outside);
            }

            normalized.Add(item: new CreationReliefMaskDocument(
                Fade: fade,
                Inside: inside,
                Outside: outside,
                Shapes: [.. mask.Shapes.Select(selector: NormalizeShape)],
                Start: start
            ));
        }

        return ((normalized.Count > 0) ? [.. normalized] : null);
    }
    private static Vector3 NormalizeSpacing(Vector3 value) =>
        new(
            x: Math.Max(val1: (float.IsFinite(f: value.X) ? value.X : 0f), val2: 0.001f),
            y: Math.Max(val1: (float.IsFinite(f: value.Y) ? value.Y : 0f), val2: 0.001f),
            z: Math.Max(val1: (float.IsFinite(f: value.Z) ? value.Z : 0f), val2: 0.001f)
        );
    // Absent stays absent so an origin-free domain op keeps its canonical bytes and hash; a non-finite literal
    // floors to the creation origin (Validate refuses it by name — this is the same defensive fallback
    // NormalizeSpacing/NormalizeAmplitude take when Normalize runs ahead of validation).
    private static DocumentVector3? NormalizeOptionalOrigin(DocumentVector3? value) {
        if (value is not { } origin) {
            return null;
        }

        return (VectorFunctions.IsFinite(vector: origin)
            ? origin
            : new DocumentVector3(value: Vector3.Zero));
    }
    // Shape/Inset/Width are left as authored (Validate refuses what is out of range, mirroring Panel's own
    // posture); only Material, a plain palette-slot clamp, needs resolving here.
    private static IReadOnlyList<ShapeTrimDocument>? NormalizeTrims(IReadOnlyList<ShapeTrimDocument>? trims) {
        if (trims is not { Count: > 0 }) {
            return null;
        }

        var normalized = new ShapeTrimDocument[trims.Count];

        for (var i = 0; (i < trims.Count); i++) {
            normalized[i] = trims[i] with {
                Material = Math.Clamp(
                value: trims[i].Material,
                max: (CreationDocument.PaletteSize - 1),
                min: 0
            ),
            };
        }

        return normalized;
    }
    // A finite, non-zero Face normalizes to unit length like a domain op's normal; absent stays absent so a
    // default-face panel keeps its canonical bytes, and a zero or non-finite one is left as authored for Validate to
    // refuse by name (NormalizeDirection would silently turn it into +X). Inset/Depth are left as authored (Validate
    // refuses what is out of range, mirroring Rounding's own posture) — only Material, a plain palette-slot clamp,
    // needs resolving here.
    private static ShapePanelDocument? NormalizePanel(ShapePanelDocument? panel) {
        if (panel is null) {
            return null;
        }

        return panel with {
            Face = ((panel.Face is { } face)
                ? ((VectorFunctions.IsFinite(vector: face) && (face.Value != Vector3.Zero))
                    ? NormalizeDirection(value: face.Value)
                    : face.Value)
                : null),
            Inset = (float.IsFinite(f: panel.Inset) ? panel.Inset : 0f),
            Depth = (float.IsFinite(f: panel.Depth) ? panel.Depth : 0f),
            Material = Math.Clamp(
                value: panel.Material,
                max: (CreationDocument.PaletteSize - 1),
                min: 0
            ),
        };
    }
    // Amount/Bulge clamp like Bend/Twist; Span is left to Validate's hard refusal (no sensible default exists for a
    // missing profile length) but still floored defensively here so a direct Normalize() call on already-invalid
    // data — bypassing Validate — cannot hand SdfProgramBuilder.AxialProfile a non-positive span. Top defaults to 0.
    private static ShapeFlareDocument? NormalizeFlare(ShapeFlareDocument? flare) {
        if (flare is null) {
            return null;
        }

        return flare with {
            Amount = Math.Clamp(
                value: (float.IsFinite(f: flare.Amount) ? flare.Amount : 0f),
                max: ShapeFlareDocument.MaxAmount,
                min: ShapeFlareDocument.MinAmount
            ),
            Bulge = Math.Clamp(
                value: (float.IsFinite(f: flare.Bulge) ? flare.Bulge : 0f),
                max: ShapeFlareDocument.MaxBulge,
                min: -ShapeFlareDocument.MaxBulge
            ),
            Span = MathF.Max(
                x: (float.IsFinite(f: flare.Span) ? flare.Span : 0f),
                y: 0.001f
            ),
            StartScale = Math.Clamp(flare.StartScale, SdfProgramBuilder.FlareMinScale, ShapeFlareDocument.MaxStartScale),
            Top = (float.IsFinite(f: (flare.Top ?? 0f)) ? (flare.Top ?? 0f) : 0f),
        };
    }

    /// <summary>Normalizes an already-schema-valid document: clamps/defaults every optional member so the in-memory
    /// model never sees a null or an out-of-range value it has to reason about (the load-time half of the document
    /// doctrine). Idempotent — <c>Normalize(Normalize(x))</c> equals <c>Normalize(x)</c> — which is what makes a
    /// saved file's own reload round-trip byte-identically. Does NOT itself validate; callers cross
    /// <see cref="ValidateOrThrow"/> first (<see cref="Canonicalize"/> always does).</summary>
    /// <param name="document">The document to normalize.</param>
    /// <returns>The normalized document.</returns>
    public static CreationDocument Normalize(CreationDocument document) {
        ArgumentNullException.ThrowIfNull(document);

        var shapes = new List<ShapeDocument>(capacity: (document.Shapes?.Count ?? 0));
        var shapeIds = new HashSet<int>();

        foreach (var shape in (document.Shapes ?? [])) {
            shapes.Add(item: NormalizeShape(shape: shape));
        }

        FoldCopies(document: document, shapes: shapes);

        foreach (var shape in shapes) {
            _ = shapeIds.Add(item: shape.Id);
        }

        return NormalizeRest(document: document, shapeIds: shapeIds, shapes: shapes);
    }

    // One shape's canonical form: every optional member at its clamp or default. A relief mask's region shapes take the
    // same form as the creation's own (NormalizeMasks).
    private static ShapeDocument NormalizeShape(ShapeDocument shape) =>
            shape with {
                Domain = NormalizeDomain(domain: shape.Domain),
                Slides = NormalizeSlides(slides: shape.Slides),
                Swings = NormalizeSwings(swings: shape.Swings),
                Bend = Math.Clamp(
                value: (shape.Bend ?? 0f),
                max: ShapeDocument.MaxBend,
                min: -ShapeDocument.MaxBend
            ),
                Blend = (shape.Blend ?? SdfBlendOp.Union),
                Dilate = Math.Clamp(
                value: (shape.Dilate ?? 0f),
                max: ShapeDocument.MaxDilate,
                min: 0f
            ),
                Group = Math.Max(
                val1: (shape.Group ?? 0),
                val2: 0
            ),
                Material = Math.Clamp(
                value: (shape.Material ?? 0),
                max: (CreationDocument.PaletteSize - 1),
                min: 0
            ),
                Onion = Math.Clamp(
                value: (shape.Onion ?? 0f),
                max: ShapeDocument.MaxOnion,
                min: 0f
            ),
                Panel = NormalizePanel(panel: shape.Panel),
                Trims = NormalizeTrims(trims: shape.Trims),
                Rotation = NormalizeRotation(rotation: shape.Rotation),
                // ShapeDocument.ZeroIsAbsent: the member at zero is the member omitted.
                Chamfer = ((shape.Chamfer == 0f) ? null : shape.Chamfer),
                Rounding = ((shape.Rounding == 0f) ? null : shape.Rounding),
                Profile = NormalizeProfile(profile: shape.Profile),
                Scale = ((shape.Scale == default)
                ? Vector3.One
                : shape.Scale),
                // A bound radius keeps its reference and is clamped where it is read (ShapeDocument.SmoothRadius).
                Smooth = ((shape.Smooth is { Reference: not null } boundSmooth)
                ? boundSmooth
                : new DocumentScalar(value: shape.SmoothRadius)),
                Twist = Math.Clamp(
                value: (shape.Twist ?? 0f),
                max: ShapeDocument.MaxTwist,
                min: -ShapeDocument.MaxTwist
            ),
                Flare = NormalizeFlare(flare: shape.Flare),
                Bumps = NormalizeBumps(bumps: shape.Bumps),
                Shear = NormalizeShear(shear: shape.Shear),
                Warp = NormalizeWarp(warp: shape.Warp),
                Displace = NormalizeDisplace(displace: shape.Displace),
                Elongate = NormalizeElongate(elongate: shape.Elongate),
                Steps = ((shape.Steps is { } steps) ? Math.Clamp(max: ShapeScope.MaxSteps, min: 1, value: steps) : null),
            };
    // Normalize's members past the shapes, given the normalized shapes and their ids.
    private static CreationDocument NormalizeRest(CreationDocument document, List<ShapeDocument> shapes, HashSet<int> shapeIds) {
        List<ChainDocument>? chains = null;

        if (document.Chains is { Count: > 0 } sourceChains) {
            chains = new List<ChainDocument>(capacity: sourceChains.Count);

            foreach (var chain in sourceChains) {
                // A chain naming any missing shape id is dropped outright — its rest geometry can never be
                // recaptured against a shape that is not there, and a partial chain has no sound IK meaning.
                if (
                    (chain.Shapes is not { Count: > 0 } memberIds) ||
                    !memberIds.All(predicate: shapeIds.Contains)
                ) {
                    continue;
                }

                var kind = (chain.Kind ?? ((memberIds.Count == 3)
                    ? ChainDocument.KindLimb
                    : ChainDocument.KindSpine));

                // "limb" is a structural invariant: exactly 3 shapes (2 bones) or it demotes to "spine" — the spine
                // solver degrades gracefully to any length, so this can never leave a chain unsolvable.
                if (
                    string.Equals(
                    a: kind,
                    b: ChainDocument.KindLimb,
                    comparisonType: StringComparison.OrdinalIgnoreCase
                ) &&
                    (memberIds.Count != 3)
                ) {
                    kind = ChainDocument.KindSpine;
                }

                chains.Add(item: chain with { Kind = kind });
            }
        }

        return (document with {
            Behavior = NormalizeBehavior(
            behavior: document.Behavior,
            shapeIds: shapeIds
        ),
            Noise = NormalizeNoise(noise: document.Noise),
            Cameras = NormalizeCreationCameras(
            cameras: document.Cameras,
            shapeIds: shapeIds
        ),
            Chains = chains,
            Drivers = NormalizeDrivers(drivers: document.Drivers),
            Effectors = NormalizeEffectors(effectors: document.Effectors),
            // A world-backed name has already resolved for validation, but its reference token remains the authored
            // source of truth. Preserve that token just like the creation's spatial document values do.
            Name = ((document.Name?.Reference is not null)
                ? document.Name
                : SanitizeName(name: (document.Name?.Value ?? "creation"))),
            Parts = ((document.Parts is { Count: > 0 } parts)
            ? parts.ToArray()
            : null),
            Schema = CreationDocument.CurrentSchema,
            Shapes = shapes,
            TextRuns = NormalizeTextRuns(textRuns: document.TextRuns),
        });
    }

    /// <summary>Validates a document's schema and structural invariants in one pass — every violation is collected
    /// rather than throwing on the first. An absent or foreign <see cref="CreationDocument.Schema"/> short-circuits to
    /// that one violation, since no other check has a defined meaning against an unrecognized document shape.
    /// Missing/malformed references that <see cref="Normalize"/> can safely self-heal (a chain or face naming a shape
    /// that no longer exists — the post-edit-deletion case) are deliberately NOT validation failures; only invariants
    /// normalization cannot repair without silently discarding meaning (duplicate ids, non-finite numerics, a
    /// palette overflowing its 16 slots, an orphaned frame transform, a feed-name collision) are.</summary>
    /// <param name="document">The document to validate, as deserialized — not yet normalized.</param>
    /// <returns>Every violation found; empty when the document is a valid <c>puck.creation.v2</c> value.</returns>
    private static IReadOnlyList<DocumentValidationError> ValidateAlone(CreationDocument document) {
        ArgumentNullException.ThrowIfNull(document);

        if (string.Equals(a: document.Schema, b: CreationDocument.RetiredSchema, comparisonType: StringComparison.Ordinal)) {
            return [new DocumentValidationError(
                    Message: $"declares '{CreationDocument.RetiredSchema}', a creation written in the retired author frame (x and z mirrored); convert it with `puck migrate frame <path>`, which writes it as '{CreationDocument.CurrentSchema}' in the engine's frame and draws it as before.",
                    Path: "schema"
                )];
        }
        if (DocumentCanonicalizer.SchemaViolationMessage(
            declared: document.Schema,
            recognized: CreationDocument.CurrentSchema
        ) is { } schemaViolation) {
            return [new DocumentValidationError(
                    Message: schemaViolation,
                    Path: "schema"
                )];
        }

        var errors = new List<DocumentValidationError>();
        var shapeIds = new HashSet<int>();
        var lookup = new CreationShapeLookup(shapes: (document.Shapes ?? []));

        for (var i = 0; (i < (document.Shapes?.Count ?? 0)); i++) {
            var shape = document.Shapes![i];

            // Each check below is handed where it reports as the shape's index and its member (ErrorPath), spelled only
            // when it refuses: a shape that passes builds no text.
            if (
                (Absent(value: shape.Position) || Absent(value: shape.Rotation) || Absent(value: shape.Scale)) &&
                ReportsAbsentMembers(
                    errors: errors,
                    members: [("position", shape.Position), ("rotation", shape.Rotation), ("scale", shape.Scale)],
                    noun: "shape",
                    path: $"shapes[{i}]",
                    subject: $"shape '{shape.Id}'"
                )
            ) {
                continue;
            }

            if (!shapeIds.Add(item: shape.Id)) {
                errors.Add(item: new(
                    Path: $"shapes[{i}].id",
                    Message: $"duplicate shape id {shape.Id}."
                ));
            }
            if (!Enum.IsDefined(value: shape.Type)) {
                errors.Add(item: new(
                    Path: $"shapes[{i}].type",
                    Message: $"primitive '{shape.Type}' is not recognized."
                ));
            }
            if ((shape.Taper is { } taper) && ((shape.Type != SdfSolidPrimitive.Prism) || !float.IsFinite(f: taper) || (taper < 0f) || (taper > 1f))) {
                errors.Add(item: new(Message: "taper requires Prism and a finite value in [0, 1].", Path: $"shapes[{i}].taper"));
            }
            if ((shape.Profile is { } profile) && ((shape.Type != SdfSolidPrimitive.Prism) || !profile.IsValid())) {
                errors.Add(item: new(Message: "profile requires Prism and valid profile parameters; Path requires cornerRadius 0 and valid bounded contours.", Path: $"shapes[{i}].profile"));
            }
            ValidatePathProfile(errors: errors, index: i, shape: shape);
            if ((shape.Lift is { } lift) && ((shape.Type != SdfSolidPrimitive.Prism) || !Enum.IsDefined(value: lift))) {
                errors.Add(item: new(Message: "lift requires Prism and one of extrude or revolve.", Path: $"shapes[{i}].lift"));
            }
            if ((shape.Rounding is { } rounding) && ((shape.Type is not (SdfSolidPrimitive.Box or SdfSolidPrimitive.Prism or SdfSolidPrimitive.Cylinder or SdfSolidPrimitive.Cone or SdfSolidPrimitive.Polyhedron)) || !float.IsFinite(f: rounding) || (rounding < 0f))) {
                errors.Add(item: new(Message: "rounding requires Box, Prism, Cylinder, Cone or Polyhedron and a finite value of at least zero.", Path: $"shapes[{i}].rounding"));
            }
            if ((shape.Chamfer is { } chamfer) && ((shape.Type is not (SdfSolidPrimitive.Box or SdfSolidPrimitive.Cylinder or SdfSolidPrimitive.Prism)) || !float.IsFinite(f: chamfer) || (chamfer < 0f))) {
                errors.Add(item: new(Message: "chamfer requires Box, Cylinder or Prism and a finite value of at least zero.", Path: $"shapes[{i}].chamfer"));
            }
            if (((shape.Chamfer ?? 0f) != 0f) && ((shape.Rounding ?? 0f) != 0f)) {
                errors.Add(item: new(Message: "chamfer and rounding cannot both be nonzero on one shape.", Path: $"shapes[{i}].chamfer"));
            }
            if ((shape.Flare is { } flare) && (!float.IsFinite(f: flare.Amount) || !float.IsFinite(f: flare.Bulge) || !float.IsFinite(f: flare.Span) || (flare.Span <= 0f) || !float.IsFinite(f: (flare.Top ?? 0f)) || (((uint)flare.Axis) > 2u) || !float.IsFinite(f: flare.StartScale) || (flare.StartScale <= 0f))) {
                errors.Add(item: new(Message: "flare requires a finite amount, bulge and top, and a finite span greater than zero.", Path: $"shapes[{i}].flare"));
            }
            ValidateShapeErode(
                errors: errors,
                index: i,
                shape: shape
            );
            ValidateCells(document: document, errors: errors, path: new ErrorPath(List: "shapes", Index: i, Member: ".cells"), shape: shape);
            ValidateShear(
                errors: errors,
                path: new ErrorPath(List: "shapes", Index: i, Member: ".shear"),
                shape: shape
            );
            ValidateBumps(
                errors: errors,
                path: new ErrorPath(List: "shapes", Index: i, Member: ".bumps"),
                shape: shape
            );
            ValidateWarpFacets(errors: errors, index: i, shape: shape);
            ValidateGlassShape(document: document, errors: errors, index: i, shape: shape, shapes: document.Shapes!);
            if ((shape.Exponent is { } exponent) && ((shape.Type != SdfSolidPrimitive.Superellipsoid) || !float.IsFinite(f: exponent) || (exponent < SdfProgramBuilder.MinSuperellipsoidExponent) || (exponent > SdfProgramBuilder.MaxSuperellipsoidExponent))) {
                errors.Add(item: new(Message: $"exponent requires Superellipsoid and a finite value in [{SdfProgramBuilder.MinSuperellipsoidExponent}, {SdfProgramBuilder.MaxSuperellipsoidExponent}].", Path: $"shapes[{i}].exponent"));
            }
            if ((shape.Polyhedron is { } polyhedron) && ((shape.Type != SdfSolidPrimitive.Polyhedron) || !Enum.IsDefined(value: polyhedron))) {
                errors.Add(item: new(Message: "polyhedron requires Polyhedron and a defined SdfPolyhedron value.", Path: $"shapes[{i}].polyhedron"));
            }
            if (shape.Piece is { } piece) {
                if ((piece.Layer is { } layer) && ((layer < 0) || (layer > ShapePieceDocument.MaxLayer))) {
                    errors.Add(item: new(Message: $"piece layer must be in [0, {ShapePieceDocument.MaxLayer}].", Path: $"shapes[{i}].piece.layer"));
                }
                if ((piece.Lane is null) != (piece.At is null)) {
                    errors.Add(item: new(Message: "piece lane and at are written together: the lane detaches the piece while it reads at or above at.", Path: $"shapes[{i}].piece"));
                } else if ((piece.Lane is { } lane) && (!SdfLanes.IsSlotLane(lane: lane) || !float.IsFinite(f: piece.At!.Value))) {
                    errors.Add(item: new(Message: "piece lane must be a body lane in [0, 3] and at a finite value.", Path: $"shapes[{i}].piece"));
                }
            }
            if (
                (shape.Blend is { } blend) &&
                !Enum.IsDefined(value: blend)
            ) {
                errors.Add(item: new(
                    Message: $"blend '{blend}' is not recognized.",
                    Path: $"shapes[{i}].blend"
                ));
            } else if ((shape.Blend is { } stairs) && (SdfFieldBlends.OperandOf(value: stairs) == SdfBlendOperand.Steps)) {
                // A stairs seam needs a radius to step over. Four field levels admit the shape's scope
                // inside a group's and a text-bearing creation's enclosing scopes.
                if (!(shape.SmoothRadius > 0f)) {
                    errors.Add(item: new(Message: $"blend '{shape.Blend}' needs a smooth radius above zero to step over.", Path: $"shapes[{i}].smooth"));
                }
                if ((shape.Steps is { } steps) && ((steps < 1) || (steps > ShapeScope.MaxSteps))) {
                    errors.Add(item: new(Message: $"steps must be in [1, {ShapeScope.MaxSteps}].", Path: $"shapes[{i}].steps"));
                }
            } else if ((shape.Blend is { } morphing) && (SdfFieldBlends.OperandOf(value: morphing) == SdfBlendOperand.Weight)) {
                if (shape.Morph is not { } morph) {
                    errors.Add(item: new(Message: "blend 'Morph' needs a morph facet naming its lane and range.", Path: $"shapes[{i}].morph"));
                } else if (!SdfLanes.IsSlotLane(lane: morph.Lane) || !float.IsFinite(f: morph.From) || !float.IsFinite(f: morph.To) || (morph.From == morph.To)) {
                    errors.Add(item: new(Message: "morph requires a lane in [0, 3] and finite, differing from and to values.", Path: $"shapes[{i}].morph"));
                }
            } else if (shape.Steps is not null) {
                errors.Add(item: new(Message: "steps requires a stairs blend.", Path: $"shapes[{i}].steps"));
            } else if (shape.Morph is not null) {
                errors.Add(item: new(Message: "morph requires blend 'Morph'.", Path: $"shapes[{i}].morph"));
            }
            if (!VectorFunctions.IsFinite(vector: shape.Position)) {
                errors.Add(item: new(
                    Message: "position is non-finite.",
                    Path: $"shapes[{i}].position"
                ));
            }
            if (!VectorFunctions.IsFinite(vector: shape.Scale)) {
                errors.Add(item: new(
                    Message: "scale is non-finite.",
                    Path: $"shapes[{i}].scale"
                ));
            } else {
                // Every emission path reads a scale's magnitude, so a negative component changes no geometry it can
                // reach — it only makes the shape's reach disagree with the bound its placement ships. Mirroring
                // already has a spelling: a symmetry domain op.
                if (
                    (shape.Scale.X < 0f) ||
                    (shape.Scale.Y < 0f) ||
                    (shape.Scale.Z < 0f)
                ) {
                    errors.Add(item: new(
                        Message: "scale has a negative component; emission reads scale magnitudes, so the sign mirrors nothing — author a mirror as a symmetry domain op.",
                        Path: $"shapes[{i}].scale"
                    ));
                }

                if (
                    Enum.IsDefined(value: shape.Type) &&
                    !SdfSolidGeometry.TryValidateScaledPrimitive(
                    refusal: out var scaleRefusal,
                    scale: shape.Scale,
                    type: shape.Type,
                    taper: (shape.Taper ?? 0.5f),
                    profile: shape.Profile,
                    lift: (shape.Lift ?? SdfLift.Extrude),
                    rounding: (shape.Rounding ?? 0f),
                    chamfer: (shape.Chamfer ?? 0f),
                    exponent: ShapeDocument.EffectiveExponent(exponent: shape.Exponent),
                    polyhedron: ShapeDocument.EffectivePolyhedron(polyhedron: shape.Polyhedron)
                )
                ) {
                    errors.Add(item: new(
                        Message: $"scale authors {scaleRefusal}.",
                        Path: $"shapes[{i}].scale"
                    ));
                }
            }
            ValidateRotation(
                errors: errors,
                path: new ErrorPath(List: "shapes", Index: i, Member: ".rotation"),
                rotation: shape.Rotation
            );
            if (
                (shape.Joint is { } joint) &&
                !VectorFunctions.IsFinite(vector: joint)
            ) {
                errors.Add(item: new(
                    Message: "joint is non-finite.",
                    Path: $"shapes[{i}].joint"
                ));
            }

            ValidateDomain(
                domain: shape.Domain,
                errors: errors,
                path: new ErrorPath(List: "shapes", Index: i, Member: ".domain")
            );
            ValidateRepeatCell(errors: errors, path: new ErrorPath(List: "shapes", Index: i, Member: ".domain[0]"), shape: shape);
            ValidateShapeAnimation(
                document: document,
                errors: errors,
                lookup: lookup,
                path: new ErrorPath(List: "shapes", Index: i),
                shape: shape
            );
            ValidatePanel(
                document: document,
                errors: errors,
                path: new ErrorPath(List: "shapes", Index: i, Member: ".panel"),
                shape: shape
            );
            ValidateTrims(
                document: document,
                errors: errors,
                lookup: lookup,
                path: new ErrorPath(List: "shapes", Index: i, Member: ".trims"),
                shape: shape
            );
            ValidateDetail(
                errors: errors,
                path: new ErrorPath(List: "shapes", Index: i, Member: ".detail"),
                shape: shape
            );
            ValidateLightsAs(errors: errors, path: new ErrorPath(List: "shapes", Index: i, Member: ".lightsAs"), shape: shape);
            ValidateCurve(
                errors: errors,
                path: new ErrorPath(List: "shapes", Index: i, Member: ".curve"),
                shape: shape
            );
        }

        ValidateDrivers(
            document: document,
            errors: errors
        );
        CreationClipCompiler.Validate(document: document, refuse: (path, message) => errors.Add(item: new(Message: message, Path: path)));
        ValidateEffectors(
            document: document,
            errors: errors,
            lookup: lookup
        );

        // The palette is judged with its named colours resolved, as the engine reads it; a name it does not declare is
        // refused by name.
        CreationColors.Validate(document: document, errors: errors);
        ValidatePalette(
            palette: (CreationColors.Resolve(document: document).Palette ?? []),
            shapes: (document.Shapes ?? []),
            errors: errors
        );
        if (document.PaletteAttach is not null) {
            errors.Add(item: new(
                Message: "sets the palette slots of the creation this one attaches to; only an attachment, validated composed onto its base, carries it.",
                Path: "paletteAttach"
            ));
        }
        ValidateFrames(
            document: document,
            errors: errors,
            shapeIds: shapeIds
        );
        ValidateParts(
            document: document,
            errors: errors
        );
        ValidateChains(
            document: document,
            errors: errors
        );
        ValidateCameras(
            document: document,
            errors: errors
        );
        ValidateBehavior(
            document: document,
            errors: errors
        );
        ValidateTextRuns(
            document: document,
            errors: errors
        );
        ValidateExtensions(
            document: document,
            errors: errors
        );
        ValidateNoise(
            document: document,
            errors: errors
        );
        ValidatePolarStride(
            document: document,
            errors: errors
        );
        ValidateVolumes(
            document: document,
            errors: errors,
            lookup: lookup
        );
        if (errors.Count == 0) {
            ValidateSkinMembers(
                document: document,
                errors: errors
            );
        }

        return errors;
    }

    // A pooled group whose seams skin bakes one mesh whose vertices ride each moving owner of the group as a member, and
    // the mesh names a member in a byte (SdfSkinLimits.MaxMembers). The rig knows each group's owners, so a group past the
    // limit is refused here, by name, rather than when its mesh is sealed during a bake. A group that creases bakes one
    // piece per owner and rides no member.
    private static void ValidateSkinMembers(CreationDocument document, List<DocumentValidationError> errors) {
        var shapes = (document.Shapes ?? []);

        if (shapes.Count <= SdfSkinLimits.MaxMembers) { return; }
        var sizes = new Dictionary<int, int>();

        foreach (var shape in shapes) {
            if ((shape.Group ?? 0) != 0) { sizes[shape.Group!.Value] = (sizes.GetValueOrDefault(key: shape.Group.Value) + 1); }
        }
        if (!sizes.Values.Any(predicate: static size => (size > SdfSkinLimits.MaxMembers))) { return; }

        var rig = CreationRig.Compile(document: document);
        var creased = CreationMotion.CreasedGroups(rig: rig);
        var operands = CreationMotion.OperandShapes(rig: rig);
        var owners = new Dictionary<int, HashSet<int>>();

        for (var index = 0; (index < shapes.Count); index++) {
            var group = (shapes[index].Group ?? 0);

            if ((group == 0) || creased.Contains(item: group) || operands[index]) { continue; }
            if (!owners.TryGetValue(key: group, value: out var slots)) { owners.Add(key: group, value: slots = []); }
            _ = slots.Add(item: rig.Owner(shape: index));
        }
        foreach (var (group, slots) in owners.OrderBy(keySelector: static entry => entry.Key)) {
            if ((slots.Count - 1) > SdfSkinLimits.MaxMembers) {
                errors.Add(item: new(
                    Message: $"group {group} skins {(slots.Count - 1)} moving members past its own slot; a mesh's vertices ride at most {SdfSkinLimits.MaxMembers}. Split the group, give shapes one owner, or let its seams crease.",
                    Path: "shapes"
                ));
            }
        }
    }

    /// <summary>Runs <see cref="Validate"/> and throws when it finds anything.</summary>
    /// <param name="document">The document to validate.</param>
    /// <param name="source">An optional source label (a file path or save handle) for the exception message.</param>
    /// <exception cref="DocumentValidationException">The document declares an absent/foreign schema, or fails a
    /// structural invariant.</exception>
    public static void ValidateOrThrow(CreationDocument document, string? source = null) =>
        DocumentCanonicalizer.ThrowIfInvalid(
            errors: Validate(document: document),
            source: source
        );
}
