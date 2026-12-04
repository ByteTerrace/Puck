using Condition = Puck.SignedDistance.SdfValue<Puck.SignedDistance.SdfCondition>;
using Scalar = Puck.SignedDistance.SdfValue<Puck.SignedDistance.SdfScalar>;
using Vector2 = Puck.SignedDistance.SdfValue<Puck.SignedDistance.SdfVector2>;
using Vector3 = Puck.SignedDistance.SdfValue<Puck.SignedDistance.SdfVector3>;
using static Puck.SignedDistance.SdfFormula;

namespace Puck.SignedDistance;

// The field's shared primitive and blend formulas: each lowers to the query evaluator's fixed-point method and the
// kernels' precise function of the same name (sdfX in HLSL, SdfX in C#). A catalogue entry selects one by naming its
// field here (SdfFieldShapes, SdfFieldBlends); the Roslyn generator reads that field from its own compiled copy of this
// source, so both readers lower one object. Interval enclosures stay hand-written facets on each entry; the affine
// enclosure the box walk meets them with is a lowering of these formulas (SdfFormula's affine reader).
// Helpers precede the formulas that call them: static fields initialize in textual order.
internal static partial class SdfFieldFormulas {
    /// <summary>The top of the exponents whose superellipsoid power norm is clamped to its certified band.</summary>
    internal const double SuperellipsoidClampedExponent = 3.0;
    /// <summary>The band floor's slope per unit of exponent past two: for 2 &lt; e &lt;= 3, convexity of
    /// 3^(1/e - 1/2) and ln(3)/4 &lt; 7/25 bound the exact Lp norm below by (1 - (7/25)(e - 2))·|q|.</summary>
    internal const double SuperellipsoidNormSlope = (7.0 / 25.0);

    private static readonly Scalar Zero = Literal(0);
    private static readonly Scalar Half = Literal(0.5);
    private static readonly Scalar One = Literal(1);
    private static readonly Scalar Two = Literal(2);
    private static readonly Scalar Three = Literal(3);
    private static readonly Scalar Six = Literal(6);
    // The carrier's least step, 2⁻¹⁶ (one raw).
    private static readonly Scalar Epsilon = Literal(1.0 / 65536.0);
    // SdfProgram.SqrtHalf and SdfProgram.SmoothRadiusMin, held by the evaluator in fixed point and generated into the
    // kernels' ISA declarations.
    private static readonly Scalar SqrtHalf = Constant("SqrtHalf", "SDF_SQRT_HALF");
    private static readonly Scalar SmoothRadiusMin = Constant("SmoothRadiusMin", "SDF_SMOOTH_RADIUS_MIN");
    private static readonly Scalar Pi = Constant("Pi", "SDF_PI");
    // SdfProgramBuilder.FlareMinScale: the least scale a flare divides by.
    private static readonly Scalar FlareMinScale = Constant("FlareMinScale", "SDF_FLARE_MIN_SCALE");
    // log2(e), which turns a natural exponent into the base-two one both carriers raise.
    private static readonly Scalar Log2E = Literal(1.4426950408889634);

    private static readonly SdfFormulaOperand<SdfVector3> Point = new("p", "p");
    private static readonly SdfFormulaOperand<SdfVector3> Data0Xyz = new("Vector(instruction)", "data0.xyz");
    // The superellipsoid's packed reciprocal radii, which only the shader reads (the fixed carrier divides instead).
    private static readonly SdfFormulaOperand<SdfVector3> Data1Yzw = new(null, "data1.yzw");
    private static readonly SdfFormulaOperand<SdfScalar> Data0X = new("instruction.Data0X", "data0.x");
    private static readonly SdfFormulaOperand<SdfScalar> Data0Y = new("instruction.Data0Y", "data0.y");
    private static readonly SdfFormulaOperand<SdfScalar> Data0Z = new("instruction.Data0Z", "data0.z");
    private static readonly SdfFormulaOperand<SdfScalar> Data0W = new("instruction.Data0W", "data0.w");
    private static readonly SdfFormulaOperand<SdfScalar> Data1Y = new("instruction.Data1Y", "data1.y");
    private static readonly SdfFormulaOperand<SdfScalar> Data1Z = new("instruction.Data1Z", "data1.z");
    private static readonly SdfFormulaOperand<SdfScalar> Data1W = new("instruction.Data1W", "data1.w");
    private static readonly SdfFormulaOperand<SdfScalar> Current = new("current", "current");
    private static readonly SdfFormulaOperand<SdfScalar> Candidate = new("candidate", "candidate");
    private static readonly SdfFormulaOperand<SdfScalar> SmoothRadius = new("smoothRadius", "smoothRadius");
    // A scope pop's own operand, which a shape's join leaves at zero: a stairs pop's step count, a morph pop's weight.
    private static readonly SdfFormulaOperand<SdfScalar> PopOperand = new("operand", "operand");
    // The walk's state, which each reader holds under its own name (SdfFormula.Dispatch).
    private static readonly SdfFormulaOperand<SdfScalar> Distance = new("distance", "distance");
    private static readonly SdfFormulaOperand<SdfScalar> DistanceScale = new("distanceScale", "distanceScale");
    // A masked relief's weight, which each reader's own row walk multiplies up (ReliefBandWeight per mask).
    private static readonly SdfFormulaOperand<SdfScalar> Weight = new("weight", "weight");
    private static readonly SdfFormulaOperand<SdfVector3> Data1Xyz = new("Vector1(instruction)", "data1.xyz");
    private static readonly SdfFormulaOperand<SdfScalar> Data1X = new("instruction.Data1X", "data1.x");
    private static readonly SdfFormulaOperand<SdfRotation> Data0Rotation = new("Rotation(instruction)", "data0");
    private static readonly SdfFormulaOperand<SdfIndex> ShapeLane = new("instruction.Shape", "SDF_INSTRUCTION_SHAPE(instructionHeader)");
    private static readonly SdfFormulaOperand<SdfIndex> BlendLane = new("instruction.Blend", "SDF_INSTRUCTION_BLEND(instructionHeader)");
    // The two axes of the plane a RotatePlane's Shape lane names: u is Y in the YZ plane and X otherwise, v is Y in the XY
    // plane and Z otherwise.
    private static readonly SdfFormulaOperand<SdfIndex> PlaneU = new("PlaneU(instruction)", "sdfPlaneU(SDF_INSTRUCTION_SHAPE(instructionHeader))");
    private static readonly SdfFormulaOperand<SdfIndex> PlaneV = new("PlaneV(instruction)", "sdfPlaneV(SDF_INSTRUCTION_SHAPE(instructionHeader))");
    // A GaussianPush's displacement: Data0.w, Data1.w, and the float whose bits its Shape lane holds.
    private static readonly SdfFormulaOperand<SdfVector3> GaussianPushVector = new("GaussianPush(instruction)", "float3(data0.w, data1.w, asfloat(SDF_INSTRUCTION_SHAPE(instructionHeader)))");
    // The lane a morph pop reads. The fixed-point reader walks static fields, where no dynamic slot is selected and
    // every lane reads zero, as the kernels' sdfFieldLane reads it there.
    private static readonly SdfFormulaOperand<SdfScalar> MorphLane = new("FixedQ4816.Zero", "sdfFieldLane(currentSlot, (uint)data0.x)");
    // A sweep's curve and radius profile, from the side table its Data0.x names (SdfShapeType.Sweep): the evaluator's
    // compiled curve and the kernels' program words (field/sdf-shapes.hlsli's sdfSweepA and the rest).
    private static readonly SdfFormulaOperand<SdfVector3> SweepA = new("SweepA(instruction)", "sdfSweepA(data0)");
    private static readonly SdfFormulaOperand<SdfVector3> SweepB = new("SweepB(instruction)", "sdfSweepB(data0)");
    private static readonly SdfFormulaOperand<SdfVector3> SweepC = new("SweepC(instruction)", "sdfSweepC(data0)");
    private static readonly SdfFormulaOperand<SdfScalar> SweepRadiusStart = new("SweepRadiusStart(instruction)", "sdfSweepRadiusStart(data0)");
    private static readonly SdfFormulaOperand<SdfScalar> SweepRadiusEnd = new("SweepRadiusEnd(instruction)", "sdfSweepRadiusEnd(data0)");
    private static readonly SdfFormulaOperand<SdfScalar> SweepBulge = new("SweepBulge(instruction)", "sdfSweepBulge(data0)");

    private static Scalar X(Vector2 value) => Scalar.Of(SdfFormulaOp.X, value);
    private static Scalar Y(Vector2 value) => Scalar.Of(SdfFormulaOp.Y, value);
    private static Scalar X(Vector3 value) => Scalar.Of(SdfFormulaOp.X, value);
    private static Scalar Y(Vector3 value) => Scalar.Of(SdfFormulaOp.Y, value);
    private static Scalar Z(Vector3 value) => Scalar.Of(SdfFormulaOp.Z, value);
    private static Vector2 Vec2(Scalar x, Scalar y) => Vector2.Of(SdfFormulaOp.Vector2, x, y);
    private static Vector3 Vec3(Scalar x, Scalar y, Scalar z) => Vector3.Of(SdfFormulaOp.Vector3, x, y, z);
    private static Vector2 XY(Vector3 value) => Vec2(X(value), Y(value));
    private static Scalar Abs(Scalar value) => Scalar.Of(SdfFormulaOp.Abs, value);
    private static Vector3 Abs(Vector3 value) => Vector3.Of(SdfFormulaOp.Abs, value);
    private static Scalar Min(Scalar a, Scalar b) => Scalar.Of(SdfFormulaOp.Min, a, b);
    private static Scalar Max(Scalar a, Scalar b) => Scalar.Of(SdfFormulaOp.Max, a, b);
    private static Scalar Clamp(Scalar value, Scalar low, Scalar high) => Scalar.Of(SdfFormulaOp.Clamp, value, low, high);
    private static Scalar Lerp(Scalar from, Scalar to, Scalar amount) => Scalar.Of(SdfFormulaOp.Lerp, from, to, amount);
    private static Scalar Length(Vector2 value) => Scalar.Of(SdfFormulaOp.Length, value);
    private static Scalar Length(Vector3 value) => Scalar.Of(SdfFormulaOp.Length, value);
    // The distance from the Y axis, the radius every revolved primitive measures.
    private static Scalar Radial(Vector3 value) => Length(Vec2(X(value), Z(value)));
    private static Scalar Dot(Vector2 a, Vector2 b) => Scalar.Of(SdfFormulaOp.Dot, a, b);
    private static Scalar Dot(Vector3 a, Vector3 b) => Scalar.Of(SdfFormulaOp.Dot, a, b);
    private static Vector2 Scale(Vector2 value, Scalar scale) => Vector2.Of(SdfFormulaOp.Multiply, value, scale);
    private static Vector3 Scale(Vector3 value, Scalar scale) => Vector3.Of(SdfFormulaOp.Multiply, value, scale);
    private static Scalar SegmentParameter(Vector2 point, Vector2 segment) => Scalar.Of(SdfFormulaOp.SegmentParameter, point, segment);
    private static Scalar SegmentParameter(Vector3 point, Vector3 segment) => Scalar.Of(SdfFormulaOp.SegmentParameter, point, segment);
    private static Scalar MinLength(Vector2 a, Vector2 b) => Scalar.Of(SdfFormulaOp.MinLength, a, b);
    private static Scalar ScaledRatio(Scalar value, Scalar scale, Scalar radius, Scalar inverseRadius) =>
        Scalar.Of(SdfFormulaOp.ScaledRatio, value, scale, radius, inverseRadius);
    private static Scalar Power(Scalar value, Scalar exponent) => Scalar.Of(SdfFormulaOp.Power, value, exponent);
    private static Scalar FiniteOr(Scalar value, Scalar fallback) => Scalar.Of(SdfFormulaOp.FiniteOr, value, fallback);
    private static Scalar Ellipse2D(Vector2 point, Scalar semiX, Scalar semiY) => Scalar.Of(SdfFormulaOp.Ellipse2D, point, semiX, semiY);
    private static Scalar Select(Condition condition, Scalar whenTrue, Scalar whenFalse) => Scalar.Of(SdfFormulaOp.Select, condition, whenTrue, whenFalse);
    private static Condition Equal(Scalar a, Scalar b) => Condition.Of(SdfFormulaOp.Equal, a, b);
    private static Scalar Floor(Scalar value) => Scalar.Of(SdfFormulaOp.Floor, value);
    private static Scalar Smoothstep(Scalar edge0, Scalar edge1, Scalar value) => Scalar.Of(SdfFormulaOp.Smoothstep, edge0, edge1, value);
    private static Vector3 Round(Vector3 value) => Vector3.Of(SdfFormulaOp.Round, value);
    private static Vector3 Clamp(Vector3 value, Vector3 low, Vector3 high) => Vector3.Of(SdfFormulaOp.Clamp, value, low, high);
    private static Vector3 Multiply(Vector3 a, Vector3 b) => Vector3.Of(SdfFormulaOp.MultiplyComponents, a, b);
    private static Vector3 Divide(Vector3 a, Vector3 b) => Vector3.Of(SdfFormulaOp.DivideComponents, a, b);
    private static Vector3 Divide(Vector3 value, Scalar divisor) => Vector3.Of(SdfFormulaOp.Divide, value, divisor);
    private static Scalar Sin(Scalar angle) => Scalar.Of(SdfFormulaOp.Sin, angle);
    private static Scalar Cos(Scalar angle) => Scalar.Of(SdfFormulaOp.Cos, angle);
    private static Scalar Exp2(Scalar value) => Scalar.Of(SdfFormulaOp.Exp2, value);
    private static Scalar Component(Vector3 value, SdfValue<SdfIndex> axis) => Scalar.Of(SdfFormulaOp.Component, value, axis);
    private static Vector3 WithComponent(Vector3 value, SdfValue<SdfIndex> axis, Scalar component) => Vector3.Of(SdfFormulaOp.WithComponent, value, axis, component);
    private static Vector3 RotateInverse(Vector3 point, SdfValue<SdfRotation> rotation) => Vector3.Of(SdfFormulaOp.RotateInverse, point, rotation);
    private static Scalar Fbm3(Vector3 q, SdfValue<SdfIndex> seed, SdfValue<SdfIndex> octaves, Scalar gain, Scalar lacunarity) =>
        Scalar.Of(SdfFormulaOp.Fbm3, q, seed, octaves, gain, lacunarity);
    private static Scalar CellDistance(Vector3 q, SdfValue<SdfIndex> seed, SdfValue<SdfIndex> mode, Scalar jitter) =>
        Scalar.Of(SdfFormulaOp.CellDistance, q, seed, mode, jitter);
    private static Vector3 Lerp(Vector3 from, Vector3 to, Scalar amount) => Vector3.Of(SdfFormulaOp.Lerp, from, to, amount);
    private static Scalar Sqrt(Scalar value) => Scalar.Of(SdfFormulaOp.Sqrt, value);
    // A value whose derivative the dual readers take as zero: a parameter the distance is stationary in, where the
    // envelope theorem makes the distance's gradient the partial one at that parameter.
    private static Scalar Detach(Scalar value) => Scalar.Of(SdfFormulaOp.Detach, value);
    private static Scalar SweepSearch(Vector3 p, Vector3 a, Vector3 b, Vector3 c, Scalar radiusStart, Scalar radiusEnd, Scalar bulge, Scalar strands, Scalar twist, Scalar strandOffset) =>
        Scalar.Of(SdfFormulaOp.SweepSearch, p, a, b, c, radiusStart, radiusEnd, bulge, strands, twist, strandOffset);

    // === Helpers ======================================================================================================

    // The exact distance to an origin-centred box from q = |p| - halfExtents: the outside part's length plus the inside
    // part's largest (never positive) component.
    private static readonly SdfFormula<SdfScalar> BoxDistance = Helper("sdfBoxDistance", static f => {
        var q = f.ParameterOf<SdfVector3>("q");
        f.Return(Length(Vec3(Max(X(q), Zero), Max(Y(q), Zero), Max(Z(q), Zero))) + Min(Max(X(q), Max(Y(q), Z(q))), Zero));
    });
    // The 2D box distance from q = |p| - halfSize.
    private static readonly SdfFormula<SdfScalar> BoxDistance2 = Helper("sdfBoxDistance2", static f => {
        var q = f.ParameterOf<SdfVector2>("q");
        f.Return(Length(Vec2(Max(X(q), Zero), Max(Y(q), Zero))) + Min(Max(X(q), Y(q)), Zero));
    });
    // The meridian point for revolving a 2D profile around Y at radial offset o.
    private static readonly SdfFormula<SdfVector2> Revolve2D = Helper<SdfVector2>("sdfRevolve2D", static f => {
        var p = f.ParameterOf<SdfVector3>("p");
        var o = f.ParameterOf<SdfScalar>("o");
        f.Return(Vec2(Radial(p) - o, Y(p)));
    });
    // An exact 2D distance d extruded to half-height h along Z and joined across the cap seam by a 45-degree bevel of
    // size c: the chamfer-intersection of the profile and the ±Z slab. Exact inside and on the surface, a 1-Lipschitz
    // lower bound outside past the bevel's vertex. c = 0 is the plain extrude to the bit: w.x + w.y never exceeds
    // √2·|max(w, 0)| plus the non-positive inside term, so the bevel arm never wins.
    private static readonly SdfFormula<SdfScalar> ExtrudeChamfer2D = Helper("sdfExtrudeChamfer2D", static f => {
        var d = f.ParameterOf<SdfScalar>("d");
        var pz = f.ParameterOf<SdfScalar>("pz");
        var h = f.ParameterOf<SdfScalar>("h");
        var c = f.ParameterOf<SdfScalar>("c");
        var w = f.Bind("w", Vec2(d, Abs(pz) - h));
        f.Return(Max(BoxDistance2.Call(w), ((X(w) + Y(w)) + c) * SqrtHalf));
    });
    // The rounded 2D box: half-extents (hx, hy), corners rounded by r within them.
    private static readonly SdfFormula<SdfScalar> RoundBox2D = Helper("sdfRoundBox2D", static f => {
        var p = f.ParameterOf<SdfVector2>("p");
        var hx = f.ParameterOf<SdfScalar>("hx");
        var hy = f.ParameterOf<SdfScalar>("hy");
        var r = f.ParameterOf<SdfScalar>("r");
        f.Return(BoxDistance2.Call(Vec2((Abs(X(p)) - hx) + r, (Abs(Y(p)) - hy) + r)) - r);
    });
    // The 45-degree-chamfered 2D box: the plain box intersected with a diagonal bevel offset by c. Exact inside and on
    // the surface, a 1-Lipschitz lower bound outside past each bevel vertex; c = 0 is the plain box to the bit, by the
    // extrude's argument.
    private static readonly SdfFormula<SdfScalar> ChamferBox2D = Helper("sdfChamferBox2D", static f => {
        var p = f.ParameterOf<SdfVector2>("p");
        var hx = f.ParameterOf<SdfScalar>("hx");
        var hy = f.ParameterOf<SdfScalar>("hy");
        var c = f.ParameterOf<SdfScalar>("c");
        var q = f.Bind("q", Vec2(Abs(X(p)) - hx, Abs(Y(p)) - hy));
        f.Return(Max(BoxDistance2.Call(q), ((X(q) + Y(q)) + c) * SqrtHalf));
    });
    // The isosceles trapezoid: r1 the bottom half-width, r2 the top, he the half-height.
    private static readonly SdfFormula<SdfScalar> Trapezoid2D = Helper("sdfTrapezoid2D", static f => {
        var p = f.ParameterOf<SdfVector2>("p");
        var r1 = f.ParameterOf<SdfScalar>("r1");
        var r2 = f.ParameterOf<SdfScalar>("r2");
        var he = f.ParameterOf<SdfScalar>("he");
        var px = f.Bind("px", Abs(X(p)));
        var py = f.Bind("py", Y(p));
        var q = f.Bind("q", Vec2(px, py));
        var k1 = f.Bind("k1", Vec2(r2, he));
        // The slanted side; the projection divides by its squared length.
        var k2 = f.Bind("k2", Vec2(r2 - r1, Two * he));
        var ca = f.Bind("ca", Vec2(px - Min(px, Select(py < Zero, r1, r2)), Abs(py) - he));
        var cb = f.Bind("cb", (q - k1) + Scale(k2, SegmentParameter(k1 - q, k2)));
        var m = f.Bind("m", MinLength(ca, cb));
        f.Return(Select((X(cb) < Zero) & (Y(ca) < Zero), -m, m));
    });
    // The superellipsoid's norm for 2 < e <= 3, clamped to its certified band around |q|, so the field stays a
    // conservative distance without assuming an error bound for the power; an overflowed float takes |q|.
    private static readonly SdfFormula<SdfScalar> ClampSuperellipsoidNorm = Helper("sdfClampSuperellipsoidNorm", static f => {
        var approximate = f.ParameterOf<SdfScalar>("approximate");
        var norm = f.ParameterOf<SdfScalar>("norm");
        var exponent = f.ParameterOf<SdfScalar>("exponent");
        var floor = (One - (Literal(SuperellipsoidNormSlope) * (exponent - Two))) * norm;
        f.Return(Clamp(FiniteOr(approximate, norm), floor, norm));
    });
    // The polynomial smooth minimum every smooth blend derives from. Both saturated endpoints return their input to the
    // bit. Far (b at least k beyond a): h is exactly one and the answer is a, so a smooth instance skipped past its
    // k-inflated cull bound leaves the accumulator exactly as evaluating it would. Near (a at least k beyond b): h is
    // exactly zero and the answer is b, where a + (b - a) is not b when |a| >> |b| — the accumulator's seed is the far
    // distance (1e9), so a segment whose first shape smooth-unions would otherwise collapse to a surface at the sample.
    private static readonly SdfFormula<SdfScalar> SmoothMinimum = Helper("sdfBlendSmoothMinimum", static f => {
        var a = f.ParameterOf<SdfScalar>("a");
        var b = f.ParameterOf<SdfScalar>("b");
        var k = f.ParameterOf<SdfScalar>("k");
        var h = f.Bind("h", Clamp(Half + ((Half * (b - a)) / k), Zero, One));
        f.ReturnIf(h <= Zero, b);
        f.ReturnIf(h >= One, a);
        f.Return(Lerp(a, b, One - h) - ((k * h) * (One - h)));
    });
    // The cubic polynomial smooth minimum (C2: its curvature has no step at the band's edge, where the quadratic's seam
    // shows a crease under a highlight): min(a, b) less k/6·h³, h = 1 − |a − b|/k, over the quadratic's band |a − b| < k.
    // Its gradient weights (1 − h²/2, h²/2) are a convex pair and it sags at most k/6, under the quadratic's k/4, so every
    // bound the quadratic's band and depth give (its halo, cull margins, sag and growth) holds for it. Outside the band it
    // returns the nearer operand to the bit, the far seed included. min(a, b) is written (a + b − |a − b|)/2, exact in
    // fixed point, so the |a − b| kink cancels against the cubic's slope at a tie and the gradient readers see no seam.
    private static readonly SdfFormula<SdfScalar> CubicSmoothMinimum = Helper("sdfBlendCubicSmoothMinimum", static f => {
        var a = f.ParameterOf<SdfScalar>("a");
        var b = f.ParameterOf<SdfScalar>("b");
        var k = f.ParameterOf<SdfScalar>("k");
        var gap = f.Bind("gap", Abs(b - a));
        f.ReturnIf(gap >= k, Min(a, b));
        var h = f.Bind("h", One - (gap / k));
        f.Return((((a + b) - gap) * Half) - ((((k * h) * h) * h) / Six));
    });

    // === The swept tube ===============================================================================================
    // A quadratic Bézier B from a through b to c, swept with a radius r tapering linearly from radiusStart to radiusEnd: the
    // union of the spheres of radius r(t) about B(t). Its field is the least gap g(t) = |p - B(t)| - r(t) over t in [0, 1];
    // each gap is 1-Lipschitz in p, so the least is exact outside and a bound inside.

    /// <summary>The Newton steps each of the tube's two brackets takes (SweepParameter).</summary>
    internal const int SweepNewtonSteps = 6;

    private static readonly SdfFormula<SdfVector3> BezierPoint = Helper<SdfVector3>("sdfBezierPoint", static f => {
        var a = f.ParameterOf<SdfVector3>("a");
        var b = f.ParameterOf<SdfVector3>("b");
        var c = f.ParameterOf<SdfVector3>("c");
        var t = f.ParameterOf<SdfScalar>("t");
        f.Return(Lerp(Lerp(a, b, t), Lerp(b, c, t), t));
    });
    // The gap from p to the tube's sphere at t.
    private static readonly SdfFormula<SdfScalar> SweepTubeGap = Helper("sdfSweepTubeGap", static f => {
        var p = f.ParameterOf<SdfVector3>("p");
        var a = f.ParameterOf<SdfVector3>("a");
        var b = f.ParameterOf<SdfVector3>("b");
        var c = f.ParameterOf<SdfVector3>("c");
        var radiusStart = f.ParameterOf<SdfScalar>("radiusStart");
        var radiusEnd = f.ParameterOf<SdfScalar>("radiusEnd");
        var t = f.ParameterOf<SdfScalar>("t");
        f.Return(Length(p - BezierPoint.Call(a, b, c, t)) - Lerp(radiusStart, radiusEnd, t));
    });
    // One bracketed Newton step toward a root of h(t) = d·v - k·|d|, with d = B(t) - p = e + t(2u + tw), v = B'(t) =
    // 2(u + tw) and k = r'(t): h is g' times |d|, so it has g's stationary points for roots and stays smooth where |d|
    // vanishes, which g' does not. The state is (t, low, high): the sign of h at t moves the bracket's end on that side to
    // t, and the Newton step from t stands where it lands inside the bracket, else its midpoint does.
    // h' = v·v + 2d·w - k(d·v)/|d|.
    private static readonly SdfFormula<SdfVector3> SweepNewton = Helper<SdfVector3>("sdfSweepNewton", static f => {
        var e = f.ParameterOf<SdfVector3>("e");
        var u = f.ParameterOf<SdfVector3>("u");
        var w = f.ParameterOf<SdfVector3>("w");
        var k = f.ParameterOf<SdfScalar>("k");
        var state = f.ParameterOf<SdfVector3>("state");
        var t = f.Bind("t", X(state));
        var d = f.Bind("d", e + Scale(Scale(u, Two) + Scale(w, t), t));
        var v = f.Bind("v", Scale(u + Scale(w, t), Two));
        var l = f.Bind("l", Max(Length(d), Epsilon));
        var dv = f.Bind("dv", Dot(d, v));
        var h = f.Bind("h", dv - (k * l));
        var slope = f.Bind("slope", (Dot(v, v) + (Two * Dot(d, w))) - (k * (dv / l)));
        var low = f.Bind("low", Select(h < Zero, t, Y(state)));
        var high = f.Bind("high", Select(h < Zero, Z(state), t));
        var newton = f.Bind("newton", t - (h / Max(slope, Epsilon)));
        f.Return(Vec3(Select(((slope > Zero) & (newton >= low)) & (newton <= high), newton, Half * (low + high)), low, high));
    });
    // The parameter of the tube's least gap. The centreline's squared distance |d|² has the derivative 4f, f(t) = w·w t³ +
    // 3u·w t² + (2u·u + e·w)t + e·u, whose own derivative 3w·w t² + 6u·w t + (2u·u + e·w) has the roots s1 <= s2. Where f
    // falls, between them, (d·v)' = 2f' < 0 makes |d| concave, and a linear taper leaves g'' = |d|'', so g has no minimum
    // there: every interior minimum lies in [0, s1] or [s2, 1]. A centreline without two such ranges splits [0, 1] at f's
    // inflection instead. Each bracket takes SweepNewtonSteps steps from its midpoint, and the answer is whichever of the
    // start, the end and the two brackets' parameters reads the least gap, the start first on a tie, so the tube never
    // reads above the gap at its start (SdfFieldEvaluator.SweepBounds rests on that).
    //
    // s1 and s2 are found on the centreline scaled to unit size (u and w over L = |u| + |w|, which moves no root in t), as
    // m ∓ √(m² − Q) with m = −u·w / w·w, the inflection, and Q = (2u·u + e·w) / (3w·w), for the fixed-point reader's
    // 2⁻¹⁶ steps. A nearly straight centreline (2 cm of bend over 35 cm) has a raw w·w of a few dozen steps, where
    // (u·w)² and w·w(2u·u + e·w) / 3 round to a step or none, and (−u·w ± √disc) / w·w then divides rounding by rounding
    // and can put both brackets at an end, so no bracket holds the tube's middle. Scaled, w·w keeps about three digits,
    // and the m form keeps both roots on m's side of zero whenever Q is positive, since √(m² − Q) is then under |m|.
    private static readonly SdfFormula<SdfScalar> SweepParameter = Helper("sdfSweepParameter", static f => {
        var p = f.ParameterOf<SdfVector3>("p");
        var a = f.ParameterOf<SdfVector3>("a");
        var b = f.ParameterOf<SdfVector3>("b");
        var c = f.ParameterOf<SdfVector3>("c");
        var radiusStart = f.ParameterOf<SdfScalar>("radiusStart");
        var radiusEnd = f.ParameterOf<SdfScalar>("radiusEnd");
        var e = f.Bind("e", a - p);
        var u = f.Bind("u", b - a);
        var w = f.Bind("w", (a - Scale(b, Two)) + c);
        var k = f.Bind("k", radiusEnd - radiusStart);
        var unit = f.Bind("unit", One / Max(Length(u) + Length(w), Epsilon));
        var unitU = f.Bind("unitU", Scale(u, unit));
        var unitW = f.Bind("unitW", Scale(w, unit));
        var ww = f.Bind("ww", Dot(unitW, unitW));
        var curved = f.Bind("curved", ww > Epsilon);
        var spread = f.Bind("spread", Max(ww, Epsilon));
        var m = f.Bind("m", -Dot(unitU, unitW) / spread);
        var discriminant = f.Bind("discriminant", (m * m) - (((Two * Dot(unitU, unitU)) + (Dot(e, unitW) * unit)) / (Three * spread)));
        var inflection = f.Bind("inflection", Select(curved, Clamp(m, Zero, One), Half));
        var root = f.Bind("root", Sqrt(Max(discriminant, Zero)));
        var split = f.Bind("split", curved & (discriminant > Zero));
        var first = f.Bind("first", Select(split, Clamp(m - root, Zero, One), inflection));
        var second = f.Bind("second", Select(split, Clamp(m + root, Zero, One), inflection));
        var below = f.Bind("below0", Vec3(Half * first, Zero, first));
        var above = f.Bind("above0", Vec3(Half * (second + One), second, One));
        for (var step = 1; step <= SweepNewtonSteps; step++) {
            below = f.Bind("below" + step, SweepNewton.Call(e, u, w, k, below));
            above = f.Bind("above" + step, SweepNewton.Call(e, u, w, k, above));
        }
        var belowT = f.Bind("belowT", X(below));
        var aboveT = f.Bind("aboveT", X(above));
        var startGap = f.Bind("startGap", SweepTubeGap.Call(p, a, b, c, radiusStart, radiusEnd, Zero));
        var endGap = f.Bind("endGap", SweepTubeGap.Call(p, a, b, c, radiusStart, radiusEnd, One));
        var belowGap = f.Bind("belowGap", SweepTubeGap.Call(p, a, b, c, radiusStart, radiusEnd, belowT));
        var aboveGap = f.Bind("aboveGap", SweepTubeGap.Call(p, a, b, c, radiusStart, radiusEnd, aboveT));
        var endsT = f.Bind("endsT", Select(endGap < startGap, One, Zero));
        var endsGap = f.Bind("endsGap", Min(startGap, endGap));
        var nearT = f.Bind("nearT", Select(belowGap < endsGap, belowT, endsT));
        var nearGap = f.Bind("nearGap", Min(endsGap, belowGap));
        f.Return(Select(aboveGap < nearGap, aboveT, nearT));
    });

    // === Shapes =======================================================================================================

    // The rounded box: halfExtents inset by the corner radius, which the result offsets back out.
    internal static readonly SdfFormula<SdfScalar> Box = Shape("sdfBox", static f => {
        var p = f.Input("p", Point);
        var halfExtents = f.Input("halfExtents", Data0Xyz);
        var r = f.Input("cornerRadius", Data0W);
        var q = f.Bind("q", Abs(p) - (halfExtents - Vec3(r, r, r)));
        f.Return(BoxDistance.Call(q) - r);
    });
    // The segment from the origin to the endpoint, widened by the radius; a zero endpoint is a sphere. The parameter is
    // projected by the carriers' widening primitive, since a rounded dot of two centimetre vectors keeps a few bits.
    internal static readonly SdfFormula<SdfScalar> Capsule = Shape("sdfCapsule", static f => {
        var p = f.Input("p", Point);
        var endpoint = f.Input("endpoint", Data0Xyz);
        var radius = f.Input("radius", Data0W);
        var h = f.Bind("h", SegmentParameter(p, endpoint));
        f.Return(Length(p - Scale(endpoint, h)) - radius);
    });
    internal static readonly SdfFormula<SdfScalar> Sphere = Shape("sdfSphere", static f => {
        var p = f.Input("p", Point);
        var radius = f.Input("radius", Data0X);
        f.Return(Length(p) - radius);
    });
    internal static readonly SdfFormula<SdfScalar> Torus = Shape("sdfTorus", static f => {
        var p = f.Input("p", Point);
        var major = f.Input("major", Data0X);
        var minor = f.Input("minor", Data0Y);
        f.Return(Length(Vec2(Radial(p) - major, Y(p))) - minor);
    });
    // Upright and centred; the radius and half-height arrive inset by the edge-rounding radius, which the result
    // offsets back out.
    internal static readonly SdfFormula<SdfScalar> Cylinder = Shape("sdfCylinder", static f => {
        var p = f.Input("p", Point);
        var radius = f.Input("radius", Data0X);
        var halfHeight = f.Input("halfHeight", Data0Y);
        var rounding = f.Input("rounding", Data1W);
        f.Return(BoxDistance2.Call(Vec2(Radial(p) - radius, Abs(Y(p)) - halfHeight)) - rounding);
    });
    internal static readonly SdfFormula<SdfScalar> Plane = Shape("sdfPlane", static f => {
        var p = f.Input("p", Point);
        var normal = f.Input("normal", Data0Xyz);
        var offset = f.Input("offset", Data0W);
        f.Return(Dot(p, normal) + offset);
    });
    // The exact 2D vesica revolved around Y: r the two circles' radius, d their half-separation (d < r), b the tip
    // half-height √(r² - d²), host-baked. Exact and convex, so the revolution is a true 3D distance.
    internal static readonly SdfFormula<SdfScalar> Vesica = Shape("sdfVesica", static f => {
        var p = f.Input("p", Point);
        var r = f.Input("r", Data0X);
        var d = f.Input("d", Data0Y);
        var b = f.Input("b", Data0Z);
        var q = f.Bind("q", Vec2(Radial(p), Abs(Y(p))));
        f.Return(Select(((Y(q) - b) * d) > (X(q) * b), Length(q - Vec2(Zero, b)), Length(q - Vec2(-d, Zero)) - r));
    });
    // The slope b = (lowerRadius - upperRadius) / height and its complement a = √(1 - b²) are host-baked.
    internal static readonly SdfFormula<SdfScalar> RoundCone = Shape("sdfRoundCone", static f => {
        var p = f.Input("p", Point);
        var lowerRadius = f.Input("lowerRadius", Data0X);
        var upperRadius = f.Input("upperRadius", Data0Y);
        var height = f.Input("height", Data0Z);
        var b = f.Input("b", Data0W);
        var a = f.Input("a", Data1Y);
        var q = f.Bind("q", Vec2(Radial(p), Y(p)));
        var k = f.Bind("k", Dot(q, Vec2(-b, a)));
        f.ReturnIf(k < Zero, Length(q) - lowerRadius);
        f.ReturnIf(k > (a * height), Length(q - Vec2(Zero, height)) - upperRadius);
        f.Return(Dot(q, Vec2(a, b)) - lowerRadius);
    });
    // The 2D family: an exact 2D profile lifted to a solid (see Lifted). Data1.z bevels an extrude's cap rims.
    internal static readonly SdfFormula<SdfScalar> RoundedRectangle = Lifted("sdfRoundedRectangle", static f => {
        var halfWidth = f.Input("halfWidth", Data0X);
        var halfHeight = f.Input("halfHeight", Data0Y);
        var cornerRadius = f.Input("cornerRadius", Data0Z);
        var cap = f.Input("capChamfer", Data1Z);
        return (point => RoundBox2D.Call(point, halfWidth, halfHeight, cornerRadius), cap);
    });
    // The profile bevels its own four corners at c and the extrude's cap rims at the same c, so a chamfered box reads
    // chamfered on all twelve edges.
    internal static readonly SdfFormula<SdfScalar> ChamferedRectangle = Lifted("sdfChamferedRectangle", static f => {
        var halfWidth = f.Input("halfWidth", Data0X);
        var halfHeight = f.Input("halfHeight", Data0Y);
        var chamfer = f.Input("chamfer", Data0Z);
        return (point => ChamferBox2D.Call(point, halfWidth, halfHeight, chamfer), chamfer);
    });
    internal static readonly SdfFormula<SdfScalar> Trapezoid = Lifted("sdfTrapezoid", static f => {
        var bottomHalfWidth = f.Input("bottomHalfWidth", Data0X);
        var topHalfWidth = f.Input("topHalfWidth", Data0Y);
        var halfHeight = f.Input("halfHeight", Data0Z);
        var cap = f.Input("capChamfer", Data1Z);
        return (point => Trapezoid2D.Call(point, bottomHalfWidth, topHalfWidth, halfHeight), cap);
    });
    internal static readonly SdfFormula<SdfScalar> Ellipse = Lifted("sdfEllipse", static f => {
        var semiX = f.Input("semiX", Data0X);
        var semiY = f.Input("semiY", Data0Y);
        var cap = f.Input("capChamfer", Data1Z);
        return (point => Ellipse2D(point, semiX, semiY), cap);
    });
    // With q = |p| · min(r) / r, d = (Σ q_i^e)^(1/e) - min(r): exactly 1-Lipschitz for every radius and every e >= 1
    // (SdfProgramBuilder.Superellipsoid's remarks hold the proof). e = 2, every ellipsoid, takes the pow-free scaled L2
    // gauge. The norm is factored as m · (Σ (q_i/m)^e)^(1/e) with m = max(q): every power's argument stays in [0, 1]
    // and the sum in [1, 3], where the plain sum reaches float infinity at |p|/r ~ 1e5 for e = 8 and saturates Q48.16
    // at |p|/r ~ 60, collapsing a far field to a few radii.
    internal static readonly SdfFormula<SdfScalar> Superellipsoid = Shape("sdfSuperellipsoid", static f => {
        var p = f.Input("p", Point);
        var radii = f.Input("radii", Data0Xyz);
        var inverseRadii = f.Input("inverseRadii", Data1Yzw);
        var exponent = f.Input("exponent", Data0W);
        var minRadius = f.Bind("minRadius", Min(X(radii), Min(Y(radii), Z(radii))));
        var absolute = f.Bind("absolute", Abs(p));
        var q = f.Bind("q", Vec3(ScaledRatio(X(absolute), minRadius, X(radii), X(inverseRadii)),
            ScaledRatio(Y(absolute), minRadius, Y(radii), Y(inverseRadii)),
            ScaledRatio(Z(absolute), minRadius, Z(radii), Z(inverseRadii))));
        f.ReturnIf(Equal(exponent, Two), Length(q) - minRadius);
        var m = f.Bind("m", Max(X(q), Max(Y(q), Z(q))));
        f.ReturnIf(m <= Zero, -minRadius);
        var ux = f.Bind("ux", Power(X(q) / m, exponent));
        var uy = f.Bind("uy", Power(Y(q) / m, exponent));
        var uz = f.Bind("uz", Power(Z(q) / m, exponent));
        var norm = f.Bind("norm", m * Power((ux + uy) + uz, One / exponent));
        f.ReturnIf((Two < exponent) & (exponent <= Literal(SuperellipsoidClampedExponent)), ClampSuperellipsoidNorm.Call(norm, Length(q), exponent) - minRadius);
        f.Return(norm - minRadius);
    });
    // The sweep (SdfShapeType.Sweep): a tube tapering linearly takes its least gap at SweepParameter's parameter, which
    // the dual readers hold constant, since the gap is stationary in t there. A bulging radius or a strand orbiting the
    // centreline takes the search primitive instead.
    internal static readonly SdfFormula<SdfScalar> Sweep = Shape("sdfSweep", static f => {
        var p = f.Input("p", Point);
        var a = f.Input("a", SweepA);
        var b = f.Input("b", SweepB);
        var c = f.Input("c", SweepC);
        var radiusStart = f.Input("radiusStart", SweepRadiusStart);
        var radiusEnd = f.Input("radiusEnd", SweepRadiusEnd);
        var bulge = f.Input("bulge", SweepBulge);
        var strands = f.Input("strands", Data0Y);
        var twist = f.Input("twist", Data0Z);
        var strandOffset = f.Input("strandOffset", Data0W);
        f.ReturnIf(Equal(bulge, Zero) & Equal(strandOffset, Zero),
            SweepTubeGap.Call(p, a, b, c, radiusStart, radiusEnd, Detach(SweepParameter.Call(p, a, b, c, radiusStart, radiusEnd))));
        f.Return(SweepSearch(p, a, b, c, radiusStart, radiusEnd, bulge, strands, twist, strandOffset));
    });

    // === Blends =======================================================================================================
    // Each composes the candidate into the running field. The smooth family floors its radius at SmoothRadiusMin; the
    // chamfer and round-seam families floor theirs at zero. No zero radius reaches the smooth or chamfer families: the
    // field graph admits it as the hard operator (SdfFieldBlends.ZeroRadiusFormOf). A groove or pipe composes a zero
    // radius by its own formula.

    internal static readonly SdfFormula<SdfScalar> Union = Blend("sdfBlendUnion", static (f, current, candidate) => Min(current, candidate));
    internal static readonly SdfFormula<SdfScalar> Subtraction = Blend("sdfBlendSubtraction", static (f, current, candidate) => Max(current, -candidate));
    internal static readonly SdfFormula<SdfScalar> Intersection = Blend("sdfBlendIntersection", static (f, current, candidate) => Max(current, candidate));
    internal static readonly SdfFormula<SdfScalar> Xor = Blend("sdfBlendXor", static (f, current, candidate) =>
        Max(Min(current, candidate), -Max(current, candidate)));
    internal static readonly SdfFormula<SdfScalar> SmoothUnion = Blend("sdfBlendSmoothUnion", static (f, current, candidate) =>
        SmoothMinimum.Call(current, candidate, SmoothK(f)));
    internal static readonly SdfFormula<SdfScalar> SmoothIntersection = Blend("sdfBlendSmoothIntersection", static (f, current, candidate) =>
        -SmoothMinimum.Call(-current, -candidate, SmoothK(f)));
    internal static readonly SdfFormula<SdfScalar> SmoothSubtraction = Blend("sdfBlendSmoothSubtraction", static (f, current, candidate) =>
        -SmoothMinimum.Call(candidate, -current, SmoothK(f)));
    internal static readonly SdfFormula<SdfScalar> CubicSmoothUnion = Blend("sdfBlendCubicSmoothUnion", static (f, current, candidate) =>
        CubicSmoothMinimum.Call(current, candidate, SmoothK(f)));
    internal static readonly SdfFormula<SdfScalar> CubicSmoothIntersection = Blend("sdfBlendCubicSmoothIntersection", static (f, current, candidate) =>
        -CubicSmoothMinimum.Call(-current, -candidate, SmoothK(f)));
    internal static readonly SdfFormula<SdfScalar> CubicSmoothSubtraction = Blend("sdfBlendCubicSmoothSubtraction", static (f, current, candidate) =>
        -CubicSmoothMinimum.Call(candidate, -current, SmoothK(f)));
    internal static readonly SdfFormula<SdfScalar> ChamferUnion = Blend("sdfBlendChamferUnion", static (f, current, candidate) =>
        Min(Min(current, candidate), ((current + candidate) - Chamfer(f)) * SqrtHalf));
    internal static readonly SdfFormula<SdfScalar> ChamferIntersection = Blend("sdfBlendChamferIntersection", static (f, current, candidate) =>
        Max(Max(current, candidate), ((current + candidate) + Chamfer(f)) * SqrtHalf));
    internal static readonly SdfFormula<SdfScalar> ChamferSubtraction = Blend("sdfBlendChamferSubtraction", static (f, current, candidate) =>
        Max(Max(current, -candidate), ((current - candidate) + Chamfer(f)) * SqrtHalf));
    internal static readonly SdfFormula<SdfScalar> GrooveUnion = Blend("sdfBlendGrooveUnion", static (f, current, candidate) =>
        Max(Min(current, candidate), Chamfer(f) - Length(Vec2(current, candidate))));
    internal static readonly SdfFormula<SdfScalar> PipeUnion = Blend("sdfBlendPipeUnion", static (f, current, candidate) =>
        Min(Min(current, candidate), Length(Vec2(current, candidate)) - Chamfer(f)));
    internal static readonly SdfFormula<SdfScalar> GrooveSubtraction = Blend("sdfBlendGrooveSubtraction", static (f, current, candidate) =>
        Max(Max(current, -candidate), Chamfer(f) - Length(Vec2(current, candidate))));
    internal static readonly SdfFormula<SdfScalar> PipeSubtraction = Blend("sdfBlendPipeSubtraction", static (f, current, candidate) =>
        Min(Max(current, -candidate), Length(Vec2(current, candidate)) - Chamfer(f)));
    // A scope pop's morph: the saved field at weight zero and the scope's candidate at weight one, each to the bit.
    internal static readonly SdfFormula<SdfScalar> Morph = Blend("sdfBlendMorph", static (f, current, candidate) => {
        var weight = f.Formula.Input("weight", PopOperand);
        return ((One - weight) * current) + (weight * candidate);
    });
    // A morph pop's weight: its lane's place between the two bounds.
    internal static readonly SdfFormula<SdfScalar> MorphWeight = Helper("sdfMorphWeight", static f => {
        var lane = f.Input("lane", MorphLane);
        var from = f.Input("from", Data0Y);
        var to = f.Input("to", Data0Z);
        f.Return(Clamp((lane - from) / (to - from), Zero, One));
    });
    // The stairs: n continuous steps of total radius r across the seam, the hard seam where either is not positive.
    internal static readonly SdfFormula<SdfScalar> StairsUnion = Stairs("sdfBlendStairsUnion", subtracts: false);
    internal static readonly SdfFormula<SdfScalar> StairsSubtraction = Stairs("sdfBlendStairsSubtraction", subtracts: true);

    // === Material winners =============================================================================================
    // Whether the candidate's material replaces the running field's. Each compare is strict, so the incumbent keeps a
    // tie: a scoped shape resting on the ground is a locus of ties.
    internal static readonly SdfFormula<SdfCondition> NearerWins = Winner("sdfNearerWins", static (current, candidate, _) => candidate < current);
    internal static readonly SdfFormula<SdfCondition> FartherWins = Winner("sdfFartherWins", static (current, candidate, _) => candidate > current);
    internal static readonly SdfFormula<SdfCondition> CutWins = Winner("sdfCutWins", static (current, candidate, _) => -candidate > current);
    // A morph hands the material over at its midpoint.
    internal static readonly SdfFormula<SdfCondition> WeightWins = Helper<SdfCondition>("sdfWeightWins", static f =>
        f.Return(f.Input("weight", PopOperand) >= Half));

    // === The stream ===================================================================================================
    // What each instruction does to the walk: a point op maps the local point (and may scale the distances read through
    // it), a field op maps the running distance. Each reader's walk, its culls and its scope stack stay its own.

    internal static readonly SdfFormula<SdfVector3> TranslatePoint = PointMap("sdfTranslatePoint", static (f, p) => p - f.Input("translation", Data0Xyz));
    internal static readonly SdfFormula<SdfVector3> RotatePoint = PointMap("sdfRotatePoint", static (f, p) => RotateInverse(p, f.Input("rotation", Data0Rotation)));
    internal static readonly SdfFormula<SdfVector3> ScalePoint = PointMap("sdfScalePoint", static (f, p) => Divide(p, f.Input("scale", Data0Xyz)));
    // The factor a Scale's shapes read their distances through: its least axis, baked by the builder.
    internal static readonly SdfFormula<SdfScalar> ScaleDistance = Helper("sdfScaleDistance", static f =>
        f.Return(f.Input("distanceScale", DistanceScale) * f.Input("factor", Data0W)));
    internal static readonly SdfFormula<SdfVector3> ElongatePoint = PointMap("sdfElongatePoint", static (f, p) => {
        var extents = f.Input("extents", Data0Xyz);
        return p - Clamp(p, -extents, extents);
    });
    private static readonly SdfFormula<SdfVector3> RepeatCell = Helper<SdfVector3>("sdfRepeatCell", f =>
        f.Return(Round(Multiply(f.ParameterOf<SdfVector3>("p"), f.ParameterOf<SdfVector3>("inverseSpacing")))));

    private static readonly SdfFormula<SdfVector3> RepeatResidual = Helper<SdfVector3>("sdfRepeatResidual", f =>
        f.Return(f.ParameterOf<SdfVector3>("p") - Multiply(f.ParameterOf<SdfVector3>("spacing"), f.ParameterOf<SdfVector3>("cell"))));

    private static readonly SdfFormula<SdfVector3> RepeatLimitedCell = Helper<SdfVector3>("sdfRepeatLimitedCell", f =>
        f.Return(Clamp(Round(Divide(f.ParameterOf<SdfVector3>("p"), f.ParameterOf<SdfVector3>("spacing"))),
            f.ParameterOf<SdfVector3>("start"), f.ParameterOf<SdfVector3>("stop"))));

    internal static readonly SdfFormula<SdfVector3> RepeatPoint = PointMap("sdfRepeatPoint", static (f, p) => {
        var spacing = f.Input("spacing", Data0Xyz);
        var inverseSpacing = f.Input("inverseSpacing", Data1Xyz);
        return RepeatResidual.Call(p, spacing, RepeatCell.Call(p, inverseSpacing));
    });

    // The fixed reader keeps the exact fixed quotient. A Q48.16 reciprocal loses too many bits to pick distant cells.
    internal static readonly SdfFormula<SdfVector3> RepeatLimitedPoint = PointMap("sdfRepeatLimitedPoint", static (f, p) => {
        var spacing = f.Input("spacing", Data0Xyz);
        var start = f.Input("start", new SdfFormulaOperand<SdfVector3>("RepeatStart(instruction)", "sdfRepeatEndpoint(instructionHeader.yzw, (uint)data0.w)"));
        var stop = f.Input("stop", new SdfFormulaOperand<SdfVector3>("RepeatStop(instruction)", "sdfRepeatEndpoint(instructionHeader.yzw >> 16u, (uint)data1.w)"));
        return RepeatResidual.Call(p, spacing, RepeatLimitedCell.Call(p, spacing, start, stop));
    });

    private static readonly SdfFormula<SdfScalar> SymmetryProjection = Helper("sdfSymmetryProjection", f =>
        f.Return(Dot(f.ParameterOf<SdfVector3>("p"), f.ParameterOf<SdfVector3>("normal")) + f.ParameterOf<SdfScalar>("offset")));

    private static readonly SdfFormula<SdfVector3> SymmetryResidual = Helper<SdfVector3>("sdfSymmetryResidual", f =>
        f.Return(f.ParameterOf<SdfVector3>("p") - Scale(f.ParameterOf<SdfVector3>("normal"), Min(f.ParameterOf<SdfScalar>("side"), Zero) * Two)));

    // The point reflected onto the positive side of the plane n·p + offset = 0.
    internal static readonly SdfFormula<SdfVector3> SymmetryPlanePoint = PointMap("sdfSymmetryPlanePoint", static (f, p) => {
        var normal = f.Input("normal", Data0Xyz);
        return SymmetryResidual.Call(p, normal, SymmetryProjection.Call(p, normal, f.Input("offset", Data0W)));
    });
    // A twist or bend (SdfOp.RotatePlane): the plane (u, v) turned into the domain by the angle rate·(p_driver - offset),
    // (u, v) to (c·u + s·v, c·v - s·u).
    internal static readonly SdfFormula<SdfVector3> RotatePlanePoint = PointMap("sdfRotatePlanePoint", static (f, p) => {
        var u = f.Input("u", PlaneU);
        var v = f.Input("v", PlaneV);
        var angle = f.Bind("angle", f.Input("rate", Data0X) * (Component(p, f.Input("driver", BlendLane)) - f.Input("offset", Data0Y)));
        var c = f.Bind("c", Cos(angle));
        var s = f.Bind("s", Sin(angle));
        var pu = f.Bind("pu", Component(p, u));
        var pv = f.Bind("pv", Component(p, v));
        return WithComponent(WithComponent(p, u, (c * pu) + (s * pv)), v, (c * pv) - (s * pu));
    });
    // A flare (SdfOp.AxialProfile): the two coordinates across the axis divided by the profile's scale
    // s = start + amount·t + bulge·sin(πt), floored at FlareMinScale, where t is the axial coordinate's place along the
    // span down from its top, held to [0, 1]. The axial coordinate stands.
    internal static readonly SdfFormula<SdfVector3> AxialProfilePoint = PointMap("sdfAxialProfilePoint", static (f, p) => {
        var axis = f.Input("axis", ShapeLane);
        var axial = f.Bind("axial", Component(p, axis));
        var t = f.Bind("t", Clamp((f.Input("top", Data0Z) - axial) * f.Input("inverseSpan", Data0W), Zero, One));
        var s = f.Bind("s", Max((f.Input("start", Data1Y) + (f.Input("amount", Data0X) * t)) + (f.Input("bulge", Data0Y) * Sin(Pi * t)), FlareMinScale));
        return WithComponent(Divide(p, s), axis, axial);
    });
    // The factor a flare's shapes read their distances through: the builder's correction for the least scale its profile
    // reaches.
    internal static readonly SdfFormula<SdfScalar> AxialProfileDistance = Helper("sdfAxialProfileDistance", static f =>
        f.Return(f.Input("distanceScale", DistanceScale) * f.Input("correction", Data1X)));
    // A shear (SdfOp.Shear): the target coordinate moved by a cubic of the driver coordinate t,
    // ((cubic·t + quadratic)·t + linear)·t.
    internal static readonly SdfFormula<SdfVector3> ShearPoint = PointMap("sdfShearPoint", static (f, p) => {
        var target = f.Input("target", ShapeLane);
        var t = f.Bind("t", Component(p, f.Input("driver", BlendLane)));
        var coefficients = f.Input("coefficients", Data0Xyz);
        return WithComponent(p, target, Component(p, target) + (((((Z(coefficients) * t) + Y(coefficients)) * t) + X(coefficients)) * t));
    });
    // A domain warp (SdfOp.DomainWarp): the point moved by amplitude·(sin(f_x·y), sin(f_y·z), sin(f_z·x)), each axis
    // driven by the next.
    internal static readonly SdfFormula<SdfVector3> DomainWarpPoint = PointMap("sdfDomainWarpPoint", static (f, p) => {
        var frequency = f.Input("frequency", Data0Xyz);
        return p + Scale(Vec3(Sin(X(frequency) * Y(p)), Sin(Y(frequency) * Z(p)), Sin(Z(frequency) * X(p))), f.Input("amplitude", Data0W));
    });
    // A Gaussian push (SdfOp.GaussianPush): the point moved back by push·e^(-|(p - centre) / radii|²), the exponential
    // raised as a power of two.
    internal static readonly SdfFormula<SdfVector3> GaussianPushPoint = PointMap("sdfGaussianPushPoint", static (f, p) => {
        var offset = f.Bind("offset", Divide(p - f.Input("centre", Data0Xyz), f.Input("radii", Data1Xyz)));
        return p - Scale(f.Input("push", GaussianPushVector), Exp2(-(Dot(offset, offset) * Log2E)));
    });

    internal static readonly SdfFormula<SdfScalar> OnionField = FieldEdit("sdfOnionField", static (f, distance) => Abs(distance) - f.Input("thickness", Data0X));
    internal static readonly SdfFormula<SdfScalar> DilateField = FieldEdit("sdfDilateField", static (f, distance) => distance - f.Input("amount", Data0X));
    internal static readonly SdfFormula<SdfScalar> CellDisplaceField = FieldEdit("sdfCellDisplaceField", static (f, distance) => {
        var p = f.Input("p", Point);
        var frequency = f.Input("frequency", Data0X);
        var amplitude = f.Input("amplitude", Data0Y);
        var jitter = f.Input("jitter", Data0Z);
        return distance + (amplitude * (CellDistance(Scale(p, frequency), f.Input("seed", ShapeLane), f.Input("mode", BlendLane), jitter) - Half));
    });
    // A sine relief (SdfOp.Displace): amplitude·sin(f_x·x)·sin(f_y·y)·sin(f_z·z) added to the running distance, the same
    // continuous field at every distance.
    internal static readonly SdfFormula<SdfScalar> DisplaceField = FieldEdit("sdfDisplaceField", static (f, distance) => {
        var p = f.Input("p", Point);
        var frequency = f.Input("frequency", Data0Xyz);
        return distance + (f.Input("amplitude", Data0W) * ((Sin(X(frequency) * X(p)) * Sin(Y(frequency) * Y(p))) * Sin(Z(frequency) * Z(p))));
    });
    // The fBm relief: the amplitude times the builder's baked 1/Σ gainᵏ times the octave sum, times its masks' weight.
    // A weight of exactly zero adds nothing and reads no noise; a weight of exactly one adds what an unmasked relief
    // adds, since both carriers multiply by one exactly.
    internal static readonly SdfFormula<SdfScalar> ReliefField = Helper("sdfReliefField", static f => {
        var distance = f.Input("distance", Distance);
        var p = f.Input("p", Point);
        var weight = f.Input("weight", Weight);
        var frequency = Vec3(f.Input("frequencyX", Data0X), f.Input("frequencyY", Data1Y), f.Input("frequencyZ", Data1Z));
        var amplitude = f.Input("amplitude", Data0Y);
        var gain = f.Input("gain", Data0Z);
        var lacunarity = f.Input("lacunarity", Data0W);
        var normalizer = f.Input("normalizer", Data1X);
        var seed = f.Input("seed", ShapeLane);
        var octaves = f.Input("octaves", BlendLane);
        f.ReturnIf(Equal(weight, Zero), distance);
        var relief = f.Bind("relief", (amplitude * normalizer) * Fbm3(Multiply(p, frequency), seed, octaves, gain, lacunarity));
        f.Return(distance + (relief * weight));
    });
    // A relief mask band's weight at its regions' distance: its outside at or beyond its end, its inside at or below
    // its start, and the smoothstep between.
    internal static readonly SdfFormula<SdfScalar> ReliefBandWeight = Helper("sdfReliefBandWeight", static f => {
        var distance = f.Input("distance", Distance);
        var start = f.ParameterOf<SdfScalar>("start");
        var end = f.ParameterOf<SdfScalar>("end");
        var inside = f.ParameterOf<SdfScalar>("inside");
        var outside = f.ParameterOf<SdfScalar>("outside");
        f.ReturnIf(distance >= end, outside);
        f.ReturnIf(distance <= start, inside);
        f.Return(inside + ((outside - inside) * Smoothstep(start, end, distance)));
    });

    // === Builders =====================================================================================================

    private static SdfFormula<SdfScalar> Helper(string name, Action<SdfFormula<SdfScalar>> build) => Helper<SdfScalar>(name, build);
    private static SdfFormula<T> Helper<T>(string name, Action<SdfFormula<T>> build) where T : struct, ISdfFormulaType {
        var formula = new SdfFormula<T>(name);
        build(formula);
        return formula;
    }
    private static SdfFormula<SdfScalar> Shape(string name, Action<SdfFormula<SdfScalar>> build) => Helper(name, build);
    private static SdfFormula<SdfVector3> PointMap(string name, Func<SdfFormula<SdfVector3>, Vector3, Vector3> map) => Helper<SdfVector3>(name, f =>
        f.Return(map(f, f.Input("p", Point))));
    private static SdfFormula<SdfScalar> FieldEdit(string name, Func<SdfFormula<SdfScalar>, Scalar, Scalar> edit) => Helper(name, f =>
        f.Return(edit(f, f.Input("distance", Distance))));
    private static SdfFormula<SdfCondition> Winner(string name, Func<Scalar, Scalar, SdfFormula<SdfCondition>, Condition> wins) => Helper<SdfCondition>(name, f =>
        f.Return(wins(f.Input("current", Current), f.Input("candidate", Candidate), f)));
    private static SdfFormula<SdfScalar> Stairs(string name, bool subtracts) => Helper(name, f => {
        var a = f.Input("current", Current);
        var b = f.Input("candidate", Candidate);
        var r = f.Input("smoothRadius", SmoothRadius);
        var n = f.Input("steps", PopOperand);
        var hard = subtracts ? Max(a, -b) : Min(a, b);
        f.ReturnIf(n < One, hard);
        f.ReturnIf(r <= Zero, hard);
        var s = f.Bind("s", r / n);
        var period = f.Bind("period", s * Two);
        var u = f.Bind("u", (subtracts ? -b : b) - r);
        var arg = f.Bind("arg", (u - a) + s);
        var m = f.Bind("m", arg - (period * Floor(arg / period)));
        var stairs = f.Bind("stairs", Half * ((u + a) + Abs(m - s)));
        f.Return(subtracts ? Max(hard, -stairs) : Min(hard, stairs));
    });

    // A 2D profile lifted to a solid, the family's one lift (data1.y > 0.5 extrudes along Z to ±liftAmount, else
    // revolves around Y at radial offset liftAmount). The profile parameters arrive inset by the edge-rounding radius
    // (data1.w), which the result offsets back out: the outward half of a morphological opening, so the solid keeps its
    // authored extent and its edges fillet. Extruding an exact profile is exact; revolving is exact where the profile
    // clears the axis and a conservative underestimate near it. Revolution has no cap seam, so it ignores the bevel.
    private static SdfFormula<SdfScalar> Lifted(string name, Func<SdfFormula<SdfScalar>, (Func<Vector2, Scalar> Profile, Scalar Cap)> declare) {
        var f = new SdfFormula<SdfScalar>(name);
        var p = f.Input("p", Point);
        var (profile, cap) = declare(f);
        var liftAmount = f.Input("liftAmount", Data0W);
        var lift = f.Input("lift", Data1Y);
        var rounding = f.Input("rounding", Data1W);
        f.ReturnIf(lift > Half, ExtrudeChamfer2D.Call(profile(XY(p)), Z(p), liftAmount, cap) - rounding);
        f.Return(profile(Revolve2D.Call(p, liftAmount)) - rounding);
        return f;
    }

    // A blend of the running field (current) and the shape's candidate. A blend that reads its radius declares it
    // through SmoothK or Chamfer, which bind the floored radius once.
    private static SdfFormula<SdfScalar> Blend(string name, Func<BlendRadius, Scalar, Scalar, Scalar> compose) {
        var f = new SdfFormula<SdfScalar>(name);
        var current = f.Input("current", Current);
        var candidate = f.Input("candidate", Candidate);
        f.Return(compose(new BlendRadius(f), current, candidate));
        return f;
    }

    private static Scalar SmoothK(BlendRadius radius) => radius.Floored("k", SmoothRadiusMin);
    private static Scalar Chamfer(BlendRadius radius) => radius.Floored("chamfer", Zero);

    // The blend's radius operand, declared and floored on first use.
    private sealed class BlendRadius(SdfFormula<SdfScalar> formula) {
        private Scalar? m_floored;

        internal SdfFormula<SdfScalar> Formula => formula;

        internal Scalar Floored(string name, Scalar floor) {
            if (m_floored is { } bound) { return bound; }
            var radius = formula.Input("smoothRadius", SmoothRadius);
            m_floored = formula.Bind(name, Max(radius, floor));
            return m_floored.Value;
        }
    }
}
