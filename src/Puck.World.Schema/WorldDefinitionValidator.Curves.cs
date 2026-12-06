using Puck.Maths;

namespace Puck.World;

public static partial class WorldDefinitionValidator {
    private static readonly float CurveMaxCoordinate = ((float)CurvatureSpline.MaxCoordinate);
    private static readonly float CurveMaxCurvature = ((float)CurvatureSpline.MaxCurvature);

    // A knot's tangentYaw must arrive already reduced to the canonical interval: FixedQ4816.FromDouble saturates
    // (rather than wraps) a finite value outside its representable range, so an authored angle outside this interval
    // would silently compile at a saturated direction unrelated to the authored periodic angle instead of refusing.
    // The slack over MathF.PI absorbs float round-trip of a double PI literal without admitting a genuinely
    // unreduced angle (e.g. one authored in turns or degrees by mistake).
    private const float TangentYawSlack = 1e-3f;

    private static readonly float CurveMaxTangentYaw = (MathF.PI + TangentYawSlack);

    private static HashSet<string> ValidateCurveDeclarations(IReadOnlyList<WorldCurveRow> curves, List<string> errors) {
        if (curves.Count > WorldCurves.MaxRows) {
            errors.Add(item: $"curves declares {curves.Count} row(s), more than {WorldCurves.MaxRows}.");
        }
        return ValidateUniqueRowNames(curves, static row => row.Name, "curves", "", errors);
    }

    internal static HashSet<string> ValidateCurves(IReadOnlyList<WorldCurveRow> curves, List<string> errors, IReadOnlyList<int>? rows = null, bool checkDeclarations = true) {
        var names = checkDeclarations ? ValidateCurveDeclarations(curves, errors) : [];

        foreach (var index in RowOrdinals(curves.Count, rows)) {
            var row = curves[index];
            var path = $"curves[{index}]";

            if (row is null) {
                errors.Add(item: $"{path} is required.");

                continue;
            }

            if ((row.Knots is null) == (row.Points is null)) {
                errors.Add(item: $"{path} declares {((row.Knots is null) ? "neither knots nor points" : "both knots and points")}; a curve is authored in exactly one of the two forms.");

                continue;
            }

            var form = ((row.Knots is null) ? "points" : "knots");
            var authored = row.AuthoredCount;
            var minimum = (row.Closed
                ? 3
                : 2
            );
            var admitted = true;

            if (authored < minimum) {
                errors.Add(item: $"{path}.{form} declares {authored}; a {(row.Closed
                    ? "closed"
                    : "open")} curve needs at least {minimum}.");

                admitted = false;
            }

            if (authored > WorldCurves.MaxKnots) {
                errors.Add(item: $"{path}.{form} declares {authored}, more than {WorldCurves.MaxKnots}.");

                admitted = false;
            }

            if (row.Points is { } points) {
                if (row.Alpha is { } alpha) {
                    RequireRange(
                        value: alpha,
                        min: 0f,
                        max: 1f,
                        name: new Subject(Member: ".alpha", Path: path),
                        errors: errors
                    );
                    admitted &= (float.IsFinite(f: alpha) && (alpha >= 0f) && (alpha <= 1f));
                }

                for (var pointIndex = 0; (pointIndex < authored); pointIndex++) {
                    admitted &= RequireCurveCoordinates(
                        errors: errors,
                        path: $"{path}.points[{pointIndex}]",
                        position: points[pointIndex].Value
                    );
                }
            } else if (row.Alpha is not null) {
                errors.Add(item: $"{path}.alpha belongs to the points form; a knots curve's shape comes from its tangents and curvatures.");

                admitted = false;
            }

            var knots = row.Knots;
            var knotCount = (knots?.Count ?? 0);

            for (var knotIndex = 0; (knotIndex < knotCount); knotIndex++) {
                var knot = knots![knotIndex];
                var knotPath = $"{path}.knots[{knotIndex}]";

                if (knot is null) {
                    errors.Add(item: $"{knotPath} is required.");

                    admitted = false;

                    continue;
                }

                var positionAdmitted = RequireCurveCoordinates(
                    errors: errors,
                    path: $"{knotPath}.position",
                    position: knot.Position.Value
                );

                RequireRange(
                    value: knot.TangentYaw,
                    min: -CurveMaxTangentYaw,
                    max: CurveMaxTangentYaw,
                    name: new Subject(Member: ".tangentYaw", Path: knotPath),
                    errors: errors
                );
                RequireRange(
                    value: knot.Curvature,
                    min: -CurveMaxCurvature,
                    max: CurveMaxCurvature,
                    name: new Subject(Member: ".curvature", Path: knotPath),
                    errors: errors
                );
                if (knot.IncomingCurvature is { } incoming) {
                    RequireRange(
                        value: incoming,
                        min: -CurveMaxCurvature,
                        max: CurveMaxCurvature,
                        name: new Subject(Member: ".incomingCurvature", Path: knotPath),
                        errors: errors
                    );
                }

                var knotAdmitted = (
                    positionAdmitted &&
                    float.IsFinite(f: knot.TangentYaw) && (MathF.Abs(x: knot.TangentYaw) <= CurveMaxTangentYaw) &&
                    float.IsFinite(f: knot.Curvature) && (MathF.Abs(x: knot.Curvature) <= CurveMaxCurvature) &&
                    ((knot.IncomingCurvature is not { } arriving) || (float.IsFinite(f: arriving) && (MathF.Abs(x: arriving) <= CurveMaxCurvature)))
                );

                if (!knotAdmitted) {
                    admitted = false;
                }
            }

            // The per-field checks above can pass every ceiling and still fail to compile: chord length, tangent/
            // curvature consistency, an unreachable root, an interior cusp, and Q32 carrier overflow are all
            // geometric facts only the exact solve can decide. Running the SAME derivation the simulation compiles
            // from catches every such refusal in one place instead of duplicating CurvatureSpline's own ladder here.
            if (admitted) {
                try {
                    _ = row.Compiled;
                } catch (CurvatureSplineException exception) {
                    errors.Add(item: $"{path} does not compile — {exception.Message}");
                }
            }
        }

        return names;
    }
    // A knot's or point's position within CurvatureSpline's coordinate bound on every axis; reports each axis that
    // leaves it and answers whether all three stand.
    private static bool RequireCurveCoordinates(System.Numerics.Vector3 position, string path, List<string> errors) {
        RequireRange(value: position.X, min: -CurveMaxCoordinate, max: CurveMaxCoordinate, name: new Subject(Member: ".x", Path: path), errors: errors);
        RequireRange(value: position.Y, min: -CurveMaxCoordinate, max: CurveMaxCoordinate, name: new Subject(Member: ".y", Path: path), errors: errors);
        RequireRange(value: position.Z, min: -CurveMaxCoordinate, max: CurveMaxCoordinate, name: new Subject(Member: ".z", Path: path), errors: errors);

        return (
            VectorFunctions.IsFinite(vector: position) &&
            (MathF.Abs(x: position.X) <= CurveMaxCoordinate) &&
            (MathF.Abs(x: position.Y) <= CurveMaxCoordinate) &&
            (MathF.Abs(x: position.Z) <= CurveMaxCoordinate)
        );
    }
}
