using Puck.Abstractions.Documents;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Puck.Assets.Documents;
using Puck.Maths;

namespace Puck.World;

/// <summary>The document-shape caps for the <c>curves</c> section — capacity ceilings
/// <see cref="WorldDefinitionValidator"/> enforces beyond what <see cref="CurvatureSpline"/>'s compiles themselves
/// refuse. The curvature, coordinate, chord and speed bounds live on <see cref="CurvatureSpline"/> itself (the one
/// source both the document validator and the compiled primitive read); this class holds only the row and section
/// sizing this document layer owns.</summary>
public static class WorldCurves {
    /// <summary>The parameterization exponent a <c>points</c> row compiles under when it authors none: the centripetal
    /// Catmull-Rom spline, which neither cusps nor crosses itself within a segment.</summary>
    public const float DefaultAlpha = 0.5f;
    /// <summary>The greatest |rate| a <c>Puck.Physics.Motion.BodyTargetSource.Curve</c> target may declare, in the
    /// curve's own arc units per second.</summary>
    public const float MaxFollowRate = 128f;
    /// <summary>The greatest number of knots, or of points, a single curve row may declare.</summary>
    public const int MaxKnots = 64;
    /// <summary>The greatest number of curve rows the section may declare.</summary>
    public const int MaxRows = 64;
}
/// <summary>The compiled <c>curves</c> row name→ordinal table a <c>Puck.Physics.Motion.BodyTargetSource.Curve</c>
/// target resolves against — the <see cref="WorldTargetRegisterTable"/> shape, sharing no ordinal space with it (a
/// curve reference is a document-row lookup, never a Drive-reach channel).</summary>
public sealed class WorldCurveTable {
    private readonly OrdinalTable m_table;

    private WorldCurveTable(OrdinalTable table) {
        m_table = table;
    }

    /// <summary>Gets the empty table.</summary>
    public static WorldCurveTable Empty { get; } = new(table: OrdinalTable.Empty);

    /// <summary>Compiles the section's row names in declaration order.</summary>
    public static WorldCurveTable Compile(IReadOnlyList<WorldCurveRow> curves) => new(table: OrdinalTable.Build(
        names: curves.Select(selector: static row => row.Name).ToArray(),
        comparer: StringComparer.Ordinal
    ));
    /// <summary>Resolves a declared curve row name to its compact index.</summary>
    public bool TryGetIndex(string name, out int index) => m_table.TryGetOrdinal(
        name: name,
        ordinal: out index
    );
}
/// <summary>
/// One authored knot of a named <c>curves</c> row: a planar position with elevation, a tangent direction, and the
/// signed curvature the compiled spline reaches there — see <see cref="Puck.Maths.CurvatureSplineKnot"/> for the
/// compiled fixed-point form and the exact <c>cross2</c> convention.
/// </summary>
/// <param name="Position">The knot's world position — X/Z are the planar curvature-solve inputs, Y the elevation the
/// curve passes through at a grade continuous across the knot (see <see cref="Puck.Maths.CurvatureSpline.Compile"/>).
/// A <see cref="DocumentVector3"/>, the same spelling every other authored position in this document uses.</param>
/// <param name="TangentYaw">The tangent direction, in radians, reduced to the canonical interval
/// <c>[-π, π]</c> (a small validator slack absorbs float round-trip of a double π literal); the unit tangent is
/// <c>(cos, sin)</c> in the XZ plane — the SAME facing convention <see cref="FixedQ4816.SinCos"/> and the engine's
/// own facing path use, pinned once here: every consumer (the camera <c>path</c> op, the sim curve-follow target)
/// reads this convention rather than re-deriving one. An angle outside the canonical interval is refused rather
/// than normalized: <see cref="FixedQ4816.FromDouble(double)"/> saturates a finite value outside its representable
/// range instead of wrapping it, so silently accepting one would compile a direction unrelated to the authored
/// angle.</param>
/// <param name="Curvature">The signed planar curvature at this knot, under the <c>cross2(a, b) = a.X·b.Z − a.Z·b.X</c>
/// convention: positive curvature turns from the tangent toward +Z faster than toward −Z. Must fall within
/// ±<see cref="CurvatureSpline.MaxCurvature"/>. The segment leaving the knot reaches it, and so does the segment
/// arriving unless <paramref name="IncomingCurvature"/> is authored.</param>
/// <param name="IncomingCurvature">The signed curvature the segment arriving at this knot reaches there, when it differs
/// from <paramref name="Curvature"/>; omitted, the curvature is continuous through the knot. An arc ending into a
/// straight authors the arc's curvature here and zero as <paramref name="Curvature"/>: the tangent stays continuous
/// while the curvature jumps. Must fall within ±<see cref="CurvatureSpline.MaxCurvature"/>.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldCurveKnot(
    DocumentVector3 Position,
    float TangentYaw,
    float Curvature,
    float? IncomingCurvature = null
);
/// <summary>
/// One named <c>curves</c> row: the engine's one authored path, which a camera rail, a producer's route, an animation
/// wave and a rule all read through <see cref="Compiled"/>. A row is authored in exactly one of two forms, both compiled
/// to the same three-dimensional cubic-Bézier spline (see <see cref="Puck.Maths.CurvatureSpline"/>): <c>knots</c>,
/// the curvature-first form for roads, whose tangent lengths the engine derives exactly (Steven Wittens'
/// construction), or <c>points</c>, positions the curve passes through as a centripetal Catmull-Rom spline. The
/// section is optional and every reference to a row is nullable, so an unauthored world is unchanged.
/// </summary>
/// <param name="Name">The row's stable name, unique within the section — the spelling every consumer's own
/// <c>curve</c> reference resolves against.</param>
/// <param name="Knots">The curvature-first knots, in curve order, or <see langword="null"/> for a <c>points</c> row.
/// An open curve needs at least two; a closed curve at least three; at most <see cref="WorldCurves.MaxKnots"/>.</param>
/// <param name="Closed">Whether the last knot or point connects back to the first. Defaults to
/// <see langword="false"/> (open).</param>
/// <param name="Points">The positions the curve passes through, in curve order, or <see langword="null"/> for a
/// <c>knots</c> row. The same counts as <paramref name="Knots"/> apply, and consecutive points stand at least
/// <see cref="CurvatureSpline.MinChordLength"/> apart.</param>
/// <param name="Alpha">The <c>points</c> form's parameterization exponent in <c>[0, 1]</c>: <c>0</c> uniform,
/// <c>0.5</c> centripetal, <c>1</c> chordal. Omitted, <see cref="WorldCurves.DefaultAlpha"/>; a <c>knots</c> row
/// authors none.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldCurveRow(
    [property: DocumentText("a curve name")] string Name,
    IReadOnlyList<WorldCurveKnot>? Knots = null,
    bool Closed = false,
    IReadOnlyList<DocumentVector3>? Points = null,
    float? Alpha = null
) {
    // Keyed on the row instance itself: an authored row is an immutable record and a live retune always installs a
    // fresh instance (never a mutation in place), so the cache can never serve a stale compile and needs no
    // invalidation of its own — the DynamicsRow.Compiled precedent, exactly. Kept off the record's own
    // equality-compared surface for the same reason that precedent gives: a lazily-populated field would make two
    // otherwise-identical rows compare unequal purely because one had been read from and the other had not.
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldCurveRow, StrongBox<CompiledCurvatureSpline>> CompiledCache = new();
    // A knots row's derivation is exact (rational root isolation) and costs whole seconds per document, and every
    // instance that loads the same document parses its own row instances, so the compile itself is shared by shape —
    // the fixed-point inputs, form and closure — across rows and instances; a compiled spline is immutable, so one
    // instance serves every row of that shape.
    private static readonly ConcurrentDictionary<CurveShape, CompiledCurvatureSpline> CompiledByShape = new();

    /// <summary>Gets how many knots or points the row authors, whichever form it is written in.</summary>
    [JsonIgnore]
    public int AuthoredCount => (Knots?.Count ?? Points?.Count ?? 0);
    /// <summary>Gets this row's compiled spline — the same derivation <see cref="WorldDefinitionValidator"/> runs at
    /// the door, so a validated row always compiles here too. Derived once per distinct shape and cached.</summary>
    /// <exception cref="CurvatureSplineException">The row does not compile. Reachable only for an unvalidated row (a
    /// hand-built candidate that skipped <see cref="WorldDefinitionValidator"/>) — the validator itself runs this
    /// same derivation and refuses by name before a validated row can be read here.</exception>
    [JsonIgnore]
    public CompiledCurvatureSpline Compiled => CompiledCache.GetValue(
        key: this,
        derive: static row => new StrongBox<CompiledCurvatureSpline>(value: CompiledByShape.GetOrAdd(
            key: row.Shape(),
            valueFactory: static shape => {
                WorldBootWork.Count(kind: WorldBootWork.CurveCompiles);

                return ((shape.Points is { } points)
                    ? CurvatureSpline.CompileThroughPoints(
                        alpha: shape.Alpha,
                        closed: shape.Closed,
                        points: points
                    )
                    : CurvatureSpline.Compile(
                        closed: shape.Closed,
                        knots: shape.Knots
                    ));
            }
        ))
    ).Value!; // the callback always constructs a non-null StrongBox.Value; StrongBox<T>.Value is merely MaybeNull-annotated.

    private sealed class CurveShape : IEquatable<CurveShape> {
        public CurveShape(bool closed, CurvatureSplineKnot[] knots, FixedVector3[]? points, FixedQ4816 alpha) {
            Alpha = alpha;
            Closed = closed;
            Knots = knots;
            Points = points;
        }

        public FixedQ4816 Alpha { get; }
        public bool Closed { get; }
        public CurvatureSplineKnot[] Knots { get; }
        public FixedVector3[]? Points { get; }

        public bool Equals(CurveShape? other) => (
            (other is not null) &&
            (other.Closed == Closed) &&
            (other.Alpha == Alpha) &&
            other.Knots.AsSpan().SequenceEqual(other: Knots) &&
            ((other.Points is null) == (Points is null)) &&
            other.Points.AsSpan().SequenceEqual(other: Points)
        );
        public override bool Equals(object? obj) => Equals(other: (obj as CurveShape));
        public override int GetHashCode() => HashCode.Combine(Closed, Alpha, SequenceHash.Of<CurvatureSplineKnot>(Knots.AsSpan()), SequenceHash.Of<FixedVector3>(Points.AsSpan()));
    }

    private CurveShape Shape() => ((Points is { } points)
        ? new CurveShape(
            alpha: FixedQ4816.FromDouble(value: (Alpha ?? WorldCurves.DefaultAlpha)),
            closed: Closed,
            knots: [],
            points: [.. points.Select(selector: static point => FixedVector3.FromVector3(value: point.Value))]
        )
        : new CurveShape(
            alpha: default,
            closed: Closed,
            knots: ToSplineKnots(),
            points: null
        ));
    private CurvatureSplineKnot[] ToSplineKnots() {
        var knots = (Knots ?? []);
        var result = new CurvatureSplineKnot[knots.Count];

        for (var index = 0; (index < knots.Count); index++) {
            var knot = knots[index];
            var position = FixedVector3.FromVector3(value: knot.Position.Value);

            result[index] = new CurvatureSplineKnot(
                Curvature: FixedQ4816.FromDouble(value: knot.Curvature),
                Elevation: position.Y,
                IncomingCurvature: ((knot.IncomingCurvature is { } incoming) ? FixedQ4816.FromDouble(value: incoming) : null),
                TangentYaw: FixedQ4816.FromDouble(value: knot.TangentYaw),
                X: position.X,
                Z: position.Z
            );
        }

        return result;
    }

    internal void RestoreCompiled(CompiledCurvatureSpline spline) {
        var held = CompiledByShape.GetOrAdd(key: Shape(), value: spline);

        _ = CompiledCache.GetValue(this, _ => new StrongBox<CompiledCurvatureSpline>(value: held));
    }
}
