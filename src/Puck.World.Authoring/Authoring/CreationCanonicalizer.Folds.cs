using System.Numerics;
using System.Runtime.InteropServices;

using Puck.Assets.Documents;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.World.Authoring;

public static partial class CreationCanonicalizer {
    private static readonly FixedQuaternion HalfTurnX = new(W: FixedQ4816.Zero, X: FixedQ4816.One, Y: FixedQ4816.Zero, Z: FixedQ4816.Zero);
    private static readonly FixedQuaternion HalfTurnY = new(W: FixedQ4816.Zero, X: FixedQ4816.Zero, Y: FixedQ4816.One, Z: FixedQ4816.Zero);
    private static readonly FixedQuaternion HalfTurnZ = new(W: FixedQ4816.Zero, X: FixedQ4816.Zero, Y: FixedQ4816.Zero, Z: FixedQ4816.One);
    private static readonly FixedQ4816 MinRepeatSpacingFixed = FixedQ4816.FromDouble(value: SdfDerivedLanes.RepeatSpacing(spacing: Vector3.Zero).X);

    // Lowers maximal contiguous runs of unreferenced, identical rigid hard-union copies to a single folded shape
    // (ShapeDomainOp.Repeat -> RepeatLimited, or 180-degree opposite ShapeDomainOp.Polar -> RepeatPolar) strictly when
    // bit-identical SdfFieldEvaluator distances hold across every sample. Smooth blends, non-uniform or non-exact steps,
    // mixed templates, asymmetric/non-convex primitives, overlapping copies, referenced shapes, and N >= 3 polar rings
    // (whose irrational Q48.16 mirror normals round differently from explicit copies) stay unlowered.
    private static void FoldCopies(CreationDocument document, List<ShapeDocument> shapes) {
        if ((shapes.Count < 2) || (document.Frames is { Count: > 0 }) || (document.AttachmentStarts is not null)) {
            return;
        }

        var (referencedIds, referencedNames) = CollectShapeReferences(document: document, shapes: shapes);
        var source = CollectionsMarshal.AsSpan(list: shapes);
        // Each run emits at most its own length. Compact the normalized list in place
        // without changing any shape the next run still has to inspect.
        var written = 0;
        var index = 0;

        while (index < source.Length) {
            var current = source[index];

            if (!IsFoldableHardUnionCopy(shape: current, referencedIds: referencedIds, referencedNames: referencedNames)) {
                source[written++] = current;
                index++;
                continue;
            }

            var end = (index + 1);

            while (
                (end < source.Length) &&
                IsFoldableHardUnionCopy(shape: source[end], referencedIds: referencedIds, referencedNames: referencedNames) &&
                SameTemplate(left: current, right: source[end])
            ) {
                end++;
            }

            var run = source[index..end];

            if ((run.Length >= 2) && (run.Length <= SdfDomainExpansion.DefaultCopyBudget) &&
                (TryFoldLinear(run: run, folded: out var folded) || TryFoldPolar(run: run, folded: out folded))) {
                source[written++] = folded;
            } else {
                run.CopyTo(destination: source[written..]);
                written += run.Length;
            }

            index = end;
        }

        if (written < source.Length) { shapes.RemoveRange(index: written, count: (source.Length - written)); }
    }

    private static (HashSet<int> Ids, HashSet<string> Names) CollectShapeReferences(CreationDocument document, List<ShapeDocument> shapes) {
        var ids = new HashSet<int>();
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);

        if (document.Chains is { Count: > 0 } chains) {
            foreach (var chain in chains) {
                if (chain.Shapes is not { Count: > 0 } members) { continue; }
                foreach (var id in members) {
                    _ = ids.Add(item: id);
                }
            }
        }

        if (document.Cameras is { Count: > 0 } cameras) {
            foreach (var camera in cameras) {
                _ = ids.Add(item: camera.ShapeId);
            }
        }

        if (document.Behavior?.Faces is { Count: > 0 } faces) {
            foreach (var face in faces) {
                if (face.ShapeId is { } id) { _ = ids.Add(item: id); }
            }
        }

        if (document.Behavior?.Sounds is { Count: > 0 } sounds) {
            foreach (var sound in sounds) {
                if (sound.ShapeId is { } id) { _ = ids.Add(item: id); }
            }
        }

        if (document.TextRuns is { Count: > 0 } textRuns) {
            foreach (var run in textRuns) {
                if (run.ShapeId is { } id) { _ = ids.Add(item: id); }
            }
        }

        if (document.Parts is { Count: > 0 } parts) {
            foreach (var part in parts) {
                _ = ids.Add(item: part.ShapeId);

                if (part.Shapes is { Count: > 0 } partShapes) {
                    foreach (var name in partShapes) {
                        if (name is { Length: > 0 }) { _ = names.Add(item: name); }
                    }
                }
            }
        }

        if (document.Effectors is { Count: > 0 } effectors) {
            foreach (var effector in effectors) {
                if (effector.Tip is { Length: > 0 }) { _ = names.Add(item: effector.Tip); }
                if (effector.Chain is not { Count: > 0 } chainNames) { continue; }
                foreach (var name in chainNames) {
                    if (name is { Length: > 0 }) { _ = names.Add(item: name); }
                }
            }
        }

        if (document.Volumes is { Count: > 0 } volumes) {
            foreach (var volume in volumes) {
                if (volume.Parent is { Length: > 0 }) { _ = names.Add(item: volume.Parent); }
            }
        }

        if (document.Clips is { Count: > 0 } clips) {
            foreach (var clip in clips) {
                if (clip.Keys is not { Count: > 0 } keys) { continue; }
                foreach (var key in keys) {
                    if (key.Poses is not { Count: > 0 } poses) { continue; }
                    foreach (var pose in poses) {
                        if (pose.Shape is { Length: > 0 }) { _ = names.Add(item: pose.Shape); }
                    }
                }
            }
        }

        if (document.Palette is { Count: > 0 } palette) {
            foreach (var entry in palette) {
                if (entry.Paints is not { Count: > 0 } paints) { continue; }
                foreach (var paint in paints) {
                    if (paint.Parent is { Length: > 0 }) { _ = names.Add(item: paint.Parent); }
                }
            }
        }

        if (document.PaletteAttach is { Count: > 0 } attachments) {
            foreach (var attach in attachments) {
                if (attach.Paints is not { Count: > 0 } paints) { continue; }
                foreach (var paint in paints) {
                    if (paint.Parent is { Length: > 0 }) { _ = names.Add(item: paint.Parent); }
                }
            }
        }

        foreach (var shape in shapes) {
            if (shape.Parent is { Length: > 0 }) { _ = names.Add(item: shape.Parent); }

            if (shape.Trims is { Count: > 0 } trims) {
                foreach (var trim in trims) {
                    if (trim.Shape is { Length: > 0 }) { _ = names.Add(item: trim.Shape); }
                }
            }
        }

        return (ids, names);
    }

    private static bool IsFoldableHardUnionCopy(ShapeDocument shape, HashSet<int> referencedIds, HashSet<string> referencedNames) {
        if (referencedIds.Contains(item: shape.Id)) {
            return false;
        }

        if ((shape.Name?.Value is { Length: > 0 } name) && referencedNames.Contains(item: name)) {
            return false;
        }

        // Only unreferenced, literal-zero hard unions with no modifying facets or transforms that alter per-copy semantics.
        if (
            (shape.Blend is not (null or SdfBlendOp.Union)) ||
            (shape.Smooth?.Reference is not null) ||
            (shape.SmoothRadius != 0f) ||
            (shape.Domain is { Count: > 0 }) ||
            (shape.Swings is { Count: > 0 }) ||
            (shape.Slides is { Count: > 0 }) ||
            (shape.Parent is not null) ||
            (shape.Joint is not null) ||
            (shape.Panel is not null) ||
            (shape.Trims is { Count: > 0 }) ||
            (shape.Flare is not null) ||
            (shape.Bumps is { Count: > 0 }) ||
            (shape.Shear is not null) ||
            (shape.Curve is not null) ||
            (shape.Erode is not null) ||
            (shape.Cells is not null) ||
            (shape.Warp is not null) ||
            (shape.Displace is not null) ||
            (shape.Elongate is not null) ||
            (shape.Steps is not null) ||
            (shape.Morph is not null) ||
            (shape.LightsAs is not null) ||
            (shape.Piece is not null) ||
            ((shape.Twist ?? 0f) != 0f) ||
            ((shape.Bend ?? 0f) != 0f) ||
            ((shape.Dilate ?? 0f) != 0f) ||
            ((shape.Onion ?? 0f) != 0f)
        ) {
            return false;
        }

        if (
            (shape.Position.Reference is not null) ||
            (shape.Rotation.Reference is not null) ||
            (shape.Scale.Reference is not null) ||
            !VectorFunctions.IsFinite(vector: shape.Position.Value) ||
            !IsFinite(rotation: shape.Rotation.Value) ||
            !VectorFunctions.IsFinite(vector: shape.Scale.Value) ||
            ((shape.Rounding is { } rounding) && (!float.IsFinite(f: rounding) || (rounding < 0f))) ||
            ((shape.Chamfer is { } chamfer) && (!float.IsFinite(f: chamfer) || (chamfer < 0f))) ||
            ((shape.Type == SdfSolidPrimitive.Superellipsoid) && (shape.Exponent is { } exponent) && (!float.IsFinite(f: exponent) || (exponent < SdfProgramBuilder.MinSuperellipsoidExponent)))
        ) {
            return false;
        }

        var scale = shape.Scale.Value;

        if (
            (scale.X < SdfSolidGeometry.MinimumScale) ||
            (scale.Y < SdfSolidGeometry.MinimumScale) ||
            (scale.Z < SdfSolidGeometry.MinimumScale)
        ) {
            return false;
        }

        return (
            (shape.Type != SdfSolidPrimitive.Plane) &&
            (shape.Type != SdfSolidPrimitive.Sweep) &&
            ((shape.Type != SdfSolidPrimitive.Prism) || (shape.Lift is null or SdfLift.Extrude)) &&
            Enum.IsDefined(value: shape.Type)
        );
    }

    // Record equality with only id, name, position and rotation ignored. Deconstruct
    // so a new positional member requires an explicit decision about copy identity.
    private static bool SameTemplate(ShapeDocument left, ShapeDocument right) {
        static bool Same<T>(T a, T b) => EqualityComparer<T>.Default.Equals(x: a, y: b);

        var (
            _, _, primitive, _, _, scale, material, blend,
            smooth, group, twist, onion, bend, dilate, domain, swings,
            slides, parent, joint, taper, profile, lift, rounding, panel,
            chamfer, trims, detail, flare, exponent, bumps, shear, curve,
            erode, cells, warp, displace, elongate, steps, morph, lightsAs,
            piece, polyhedron
        ) = left;
        return (
            Same(primitive, right.Type) && Same(scale, right.Scale) &&
            Same(material, right.Material) && Same(blend, right.Blend) &&
            Same(smooth, right.Smooth) && Same(group, right.Group) &&
            Same(twist, right.Twist) && Same(onion, right.Onion) &&
            Same(bend, right.Bend) && Same(dilate, right.Dilate) &&
            Same(domain, right.Domain) && Same(swings, right.Swings) &&
            Same(slides, right.Slides) && Same(parent, right.Parent) &&
            Same(joint, right.Joint) && Same(taper, right.Taper) &&
            Same(profile, right.Profile) && Same(lift, right.Lift) &&
            Same(rounding, right.Rounding) && Same(panel, right.Panel) &&
            Same(chamfer, right.Chamfer) && Same(trims, right.Trims) &&
            Same(detail, right.Detail) && Same(flare, right.Flare) &&
            Same(exponent, right.Exponent) && Same(bumps, right.Bumps) &&
            Same(shear, right.Shear) && Same(curve, right.Curve) &&
            Same(erode, right.Erode) && Same(cells, right.Cells) &&
            Same(warp, right.Warp) && Same(displace, right.Displace) &&
            Same(elongate, right.Elongate) && Same(steps, right.Steps) &&
            Same(morph, right.Morph) && Same(lightsAs, right.LightsAs) &&
            Same(piece, right.Piece) && Same(polyhedron, right.Polyhedron)
        );
    }

    private static bool TryFoldLinear(ReadOnlySpan<ShapeDocument> run, out ShapeDocument folded) {
        folded = run[0];

        var firstRot = FixedQuaternion.FromQuaternion(value: run[0].Rotation.Value);

        if (!IsIdentityOrAxisHalfTurn(rotation: firstRot)) {
            return false;
        }

        var xs = new SortedSet<long>();
        var ys = new SortedSet<long>();
        var zs = new SortedSet<long>();
        var occupied = new HashSet<(long X, long Y, long Z)>(capacity: run.Length);

        foreach (var copy in run) {
            var q = FixedQuaternion.FromQuaternion(value: copy.Rotation.Value);

            if (!SameQuaternionOrientation(left: q, right: firstRot)) {
                return false;
            }

            var p = FixedVector3.FromVector3(value: copy.Position.Value);

            if (!occupied.Add(item: (p.X.Value, p.Y.Value, p.Z.Value))) {
                return false;
            }

            _ = xs.Add(item: p.X.Value);
            _ = ys.Add(item: p.Y.Value);
            _ = zs.Add(item: p.Z.Value);
        }

        var gridProduct = ((((long)xs.Count) * ys.Count) * zs.Count);

        if (gridProduct != run.Length) {
            return false;
        }

        var symX = (xs.Count > 1);
        var symY = (ys.Count > 1);
        var symZ = (zs.Count > 1);

        if (!IsConvexSymmetricOnAxes(shape: run[0], symX: symX, symY: symY, symZ: symZ)) {
            return false;
        }

        if (
            !TryExactArithmeticProgression(sortedRaws: xs, anchorFloat: out var anchorX, stepFloat: out var stepX) ||
            !TryExactArithmeticProgression(sortedRaws: ys, anchorFloat: out var anchorY, stepFloat: out var stepY) ||
            !TryExactArithmeticProgression(sortedRaws: zs, anchorFloat: out var anchorZ, stepFloat: out var stepZ)
        ) {
            return false;
        }

        var xsArr = xs.ToArray();
        var ysArr = ys.ToArray();
        var zsArr = zs.ToArray();

        for (var ix = 0; (ix < xsArr.Length); ix++) {
            for (var iy = 0; (iy < ysArr.Length); iy++) {
                for (var iz = 0; (iz < zsArr.Length); iz++) {
                    if (!occupied.Contains(item: (xsArr[ix], ysArr[iy], zsArr[iz]))) {
                        return false;
                    }
                }
            }
        }

        var anchor = new Vector3(x: anchorX, y: anchorY, z: anchorZ);
        var spacing = new Vector3(x: stepX, y: stepY, z: stepZ);
        var stop = new Vector3(x: (xs.Count - 1), y: (ys.Count - 1), z: (zs.Count - 1));
        var repeatOp = NormalizeDomainOp(op: new ShapeDomainOp.Repeat(
            Origin: ((anchor == Vector3.Zero) ? null : new DocumentVector3(value: anchor)),
            Spacing: spacing,
            Start: Vector3.Zero,
            Stop: stop
        ));
        var candidate = run[0] with {
            Domain = [repeatOp],
            Position = anchor,
        };

        if (CreationStampEmitter.ShapeSubjectStampBox(shape: candidate, transform: CreationFrame) is not { } box) {
            return false;
        }

        // Strict cell containment: ValidateRepeatCell passes with zero slack and no adjacent copy crosses a wall.
        var clampedSpacing = SdfDerivedLanes.RepeatSpacing(spacing: spacing);

        if (clampedSpacing != spacing) {
            return false;
        }

        var half = (0.5f * clampedSpacing);

        for (var axis = 0; (axis < 3); axis++) {
            if (stop[axis] == 0f) { continue; }

            var wallLow = (anchor[axis] - half[axis]);
            var wallHigh = (anchor[axis] + half[axis]);

            if ((box.Low[axis] < wallLow) || (box.High[axis] > wallHigh)) {
                return false;
            }
        }

        if (ShapeDomainOps.ToDomainOps(domain: candidate.Domain, subject: candidate.Position.Value) is not [SdfDomainOp.Repeat engineRepeat]) {
            return false;
        }

        if (SdfDomainOps.CentreOf(repeat: engineRepeat) != anchor) {
            return false;
        }

        folded = candidate;
        return true;
    }

    private static bool TryExactArithmeticProgression(SortedSet<long> sortedRaws, out float anchorFloat, out float stepFloat) {
        var count = sortedRaws.Count;
        var firstRaw = sortedRaws.Min;
        anchorFloat = ((float)((double)FixedQ4816.FromRawBits(value: firstRaw)));

        if (FixedQ4816.FromDouble(value: anchorFloat).Value != firstRaw) {
            stepFloat = 1f;
            return false;
        }

        if (count == 1) {
            stepFloat = 1f;
            return true;
        }

        using var enumerator = sortedRaws.GetEnumerator();
        _ = enumerator.MoveNext();
        var prev = enumerator.Current;
        _ = enumerator.MoveNext();
        var second = enumerator.Current;
        var stepRaw = (((Int128)second) - prev);

        if ((stepRaw <= 0) || (stepRaw < MinRepeatSpacingFixed.Value) || (stepRaw > long.MaxValue)) {
            stepFloat = 0f;
            return false;
        }

        var expectedIndex = 2L;

        while (enumerator.MoveNext()) {
            var expectedRaw = (((Int128)firstRaw) + (((Int128)expectedIndex) * stepRaw));

            if (expectedRaw != enumerator.Current) {
                stepFloat = 0f;
                return false;
            }

            expectedIndex++;
        }

        stepFloat = ((float)((double)FixedQ4816.FromRawBits(value: ((long)stepRaw))));

        return (FixedQ4816.FromDouble(value: stepFloat).Value == ((long)stepRaw));
    }

    private static bool TryFoldPolar(ReadOnlySpan<ShapeDocument> run, out ShapeDocument folded) {
        folded = run[0];

        if (run.Length != 2) {
            return false;
        }

        var q0 = FixedQuaternion.FromQuaternion(value: run[0].Rotation.Value);
        var q1 = FixedQuaternion.FromQuaternion(value: run[1].Rotation.Value);

        if (!IsIdentityOrAxisHalfTurn(rotation: q0) || !IsIdentityOrAxisHalfTurn(rotation: q1)) {
            return false;
        }

        var p0 = FixedVector3.FromVector3(value: run[0].Position.Value);
        var p1 = FixedVector3.FromVector3(value: run[1].Position.Value);

        foreach (var axis in ((SdfAxis[])[SdfAxis.Y, SdfAxis.X, SdfAxis.Z])) {
            var (u, v) = SdfDomainOp.Polar.PlaneOf(axis: axis);
            var w = ((3 - u) - v);

            if ((p0[w] != p1[w]) || (p0[v] != p1[v]) || (p0[u] == p1[u])) {
                continue;
            }

            var (posShape, negShape, posPos, negPos, posQ, negQ) = ((p0[u] > p1[u])
                ? (run[0], run[1], p0, p1, q0, q1)
                : (run[1], run[0], p1, p0, q1, q0));

            // Half-turn relationship in FixedQuaternion (ignoring double-cover sign ±q).
            var rotatedPos = (HalfTurnQuaternion(axis: axis) * posQ);

            if (!SameQuaternionOrientation(left: negQ, right: rotatedPos)) {
                continue;
            }

            // Equal step on both sides in Q48.16 (midpoint sum on u must be even so originU is exact).
            var posURaw = posPos[u].Value;
            var negURaw = negPos[u].Value;

            if (((posURaw ^ negURaw) & 1L) != 0L) {
                continue;
            }

            var originURaw = ((posURaw >> 1) + (negURaw >> 1) + (posURaw & negURaw & 1L));
            var originVRaw = posPos[v].Value;
            var originUFloat = ((float)((double)FixedQ4816.FromRawBits(value: originURaw)));
            var originVFloat = ((float)((double)FixedQ4816.FromRawBits(value: originVRaw)));

            if (
                (FixedQ4816.FromDouble(value: originUFloat).Value != originURaw) ||
                (FixedQ4816.FromDouble(value: originVFloat).Value != originVRaw)
            ) {
                continue;
            }

            var symX = ((u == 0) || (v == 0));
            var symY = ((u == 1) || (v == 1));
            var symZ = ((u == 2) || (v == 2));

            if (!IsConvexSymmetricOnAxes(shape: posShape, symX: symX, symY: symY, symZ: symZ)) {
                continue;
            }

            var originVec = Vector3.Zero;
            originVec[u] = originUFloat;
            originVec[v] = originVFloat;

            var fixedOrigin = FixedVector3.FromVector3(value: originVec);

            if (
                (fixedOrigin[u].Value != originURaw) ||
                (fixedOrigin[v].Value != originVRaw) ||
                (fixedOrigin[w].Value != 0L) ||
                (posShape.Position.Value[v] != originVFloat) ||
                (posShape.Position.Value[u] <= originUFloat)
            ) {
                continue;
            }

            if (FixedQ4816.FromDouble(value: (posShape.Position.Value[u] - originUFloat)).Value != (posURaw - originURaw)) {
                continue;
            }

            var polarOp = NormalizeDomainOp(op: new ShapeDomainOp.Polar(
                Axis: axis,
                Count: 2,
                MaterialStride: 0,
                Mirror: false,
                Origin: ((originVec == Vector3.Zero) ? null : new DocumentVector3(value: originVec))
            ));
            var candidate = posShape with {
                Domain = [polarOp],
                Id = run[0].Id,
            };

            if (CreationStampEmitter.ShapeSubjectStampBox(shape: candidate, transform: CreationFrame) is not { } box) {
                continue;
            }

            // Sector 0 owns u >= origin[u]; refuse if the shape's box crosses the dividing wall u = origin[u].
            if (box.Low[u] < originVec[u]) {
                continue;
            }

            folded = candidate;
            return true;
        }

        return false;
    }

    private static bool IsFinite(Quaternion rotation) =>
        float.IsFinite(f: rotation.X) &&
        float.IsFinite(f: rotation.Y) &&
        float.IsFinite(f: rotation.Z) &&
        float.IsFinite(f: rotation.W);

    private static bool IsConvexSymmetricOnAxes(ShapeDocument shape, bool symX, bool symY, bool symZ) {
        switch (shape.Type) {
            case SdfSolidPrimitive.Sphere:
            case SdfSolidPrimitive.Box:
            case SdfSolidPrimitive.Cylinder:
            case SdfSolidPrimitive.Capsule:
            case SdfSolidPrimitive.Ellipsoid:
            case SdfSolidPrimitive.Superellipsoid:
                return true;
            case SdfSolidPrimitive.Cone:
                return !symY;
            case SdfSolidPrimitive.Polyhedron:
                return SdfPolyhedra.GroupOf(solid: ShapeDocument.EffectivePolyhedron(polyhedron: shape.Polyhedron)) is
                    (SdfReflectionGroup.Octahedral or SdfReflectionGroup.Icosahedral);
            case SdfSolidPrimitive.Prism:
                if (shape.Lift is not (null or SdfLift.Extrude)) {
                    return false;
                }

                return (shape.Profile?.Kind is
                    SdfPrismProfileKind.Ellipse or
                    SdfPrismProfileKind.RoundedRectangle or
                    SdfPrismProfileKind.ChamferedRectangle);
            default:
                return false;
        }
    }

    private static bool IsIdentityOrAxisHalfTurn(in FixedQuaternion rotation) {
        var zeroX = (rotation.X.Value == 0L);
        var zeroY = (rotation.Y.Value == 0L);
        var zeroZ = (rotation.Z.Value == 0L);
        var zeroW = (rotation.W.Value == 0L);

        if (zeroX && zeroY && zeroZ && ((rotation.W.Value == FixedQ4816.One.Value) || (rotation.W.Value == -FixedQ4816.One.Value))) {
            return true;
        }

        if (zeroY && zeroZ && zeroW && ((rotation.X.Value == FixedQ4816.One.Value) || (rotation.X.Value == -FixedQ4816.One.Value))) {
            return true;
        }

        if (zeroX && zeroZ && zeroW && ((rotation.Y.Value == FixedQ4816.One.Value) || (rotation.Y.Value == -FixedQ4816.One.Value))) {
            return true;
        }

        return (zeroX && zeroY && zeroW && ((rotation.Z.Value == FixedQ4816.One.Value) || (rotation.Z.Value == -FixedQ4816.One.Value)));
    }

    private static bool SameQuaternionOrientation(in FixedQuaternion left, in FixedQuaternion right) =>
        (left == right) ||
        ((left.X.Value == -right.X.Value) &&
         (left.Y.Value == -right.Y.Value) &&
         (left.Z.Value == -right.Z.Value) &&
         (left.W.Value == -right.W.Value));

    private static FixedQuaternion HalfTurnQuaternion(SdfAxis axis) => axis switch {
        SdfAxis.X => HalfTurnX,
        SdfAxis.Z => HalfTurnZ,
        _ => HalfTurnY,
    };
}
