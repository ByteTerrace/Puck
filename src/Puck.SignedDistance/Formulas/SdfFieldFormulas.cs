using Condition = Puck.SignedDistance.SdfValue<Puck.SignedDistance.SdfCondition>;
using Scalar = Puck.SignedDistance.SdfValue<Puck.SignedDistance.SdfScalar>;
using Vector2 = Puck.SignedDistance.SdfValue<Puck.SignedDistance.SdfVector2>;
using Vector3 = Puck.SignedDistance.SdfValue<Puck.SignedDistance.SdfVector3>;
using static Puck.SignedDistance.SdfFormula;

namespace Puck.SignedDistance;

// The field's shared primitive and blend formulas: each lowers to the query evaluator's fixed-point method and the
// kernels' precise function of the same name (sdfX in HLSL, SdfX in C#). A catalogue entry selects one by naming its
// field here (SdfFieldShapes, SdfFieldBlends); the Roslyn generator reads that field from its own compiled copy of this
// source, so both readers lower one object. The box walk's interval enclosures are a lowering of these formulas too
// (SdfFormula's interval reader) wherever an entry declares its box rule Lowered, and the affine enclosure the walk meets
// them with is another (SdfFormula's affine reader); an entry whose formula reads a node the interval reader has no rule
// for, or whose lowering would enclose more loosely than a rule of its own, keeps a hand-written facet. A helper whose
// lowering alone would widen a box at every use (a mirror fold, a fold's uniform angle) is marked BoxRule instead, and
// both box readers call the evaluator's rule for it.
// Helpers precede the formulas that call them: static fields initialize in textual order.
internal static partial class SdfFieldFormulas {
    /// <summary>The top of the exponents whose superellipsoid power norm is clamped to its certified band.</summary>
    internal const double SuperellipsoidClampedExponent = 3.0;
    /// <summary>The band floor's slope per unit of exponent past two: for 2 &lt; e &lt;= 3, convexity of
    /// 3^(1/e - 1/2) and ln(3)/4 &lt; 7/25 bound the exact Lp norm below by (1 - (7/25)(e - 2))·|q|.</summary>
    internal const double SuperellipsoidNormSlope = (7.0 / 25.0);

    private static readonly Scalar Zero = Literal(0);
    private static readonly Scalar Quarter = Literal(0.25);
    private static readonly Scalar Half = Literal(0.5);
    private static readonly Scalar One = Literal(1);
    private static readonly Scalar Two = Literal(2);
    private static readonly Scalar Three = Literal(3);
    private static readonly Scalar Four = Literal(4);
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
    // log2(e), which turns a natural exponent into the base-two one both carriers raise, and ln 2, which turns a
    // base-two logarithm into the natural one.
    private static readonly Scalar Log2E = Literal(1.4426950408889634);
    private static readonly Scalar Ln2 = Literal(0.6931471805599453);
    // √3/2, the hex lattice's row height per pitch and its mirrors' sine.
    private static readonly Scalar HalfSqrt3 = Literal(0.8660254037844386);
    // SDF_LOGSPHERE_MIN_RADIUS: the least radius a log sphere takes the logarithm of, so the origin's stays finite.
    private static readonly Scalar LogSphereMinRadius = Constant("LogSphereMinRadius", "SDF_LOGSPHERE_MIN_RADIUS");
    // SdfProgramBuilder.LaneErodeRaggedAmount: how far a lane erosion's noise moves its front.
    private static readonly Scalar LaneErodeRaggedAmount = Constant("LaneErodeRaggedAmount", "SDF_LANE_ERODE_RAGGED_AMOUNT");
    // SdfWallpaperFold.MaximumHexCoordinate, the farthest fold-plane coordinate a hex fold reads: the kernels' float sums
    // overflow past it, and no fixed-point coordinate reaches it.
    private static readonly Scalar HexCoordinateMax = Constant("FixedQ4816.MaxValue", "SDF_WALLPAPER_HEX_COORDINATE_MAX");
    // The wallpaper groups a fold's formula tells apart (SdfWallpaperGroup, the kernels' SDF_WPG_*).
    private static readonly SdfValue<SdfIndex> WallpaperP3 = IndexConstant("((uint)SdfWallpaperGroup.P3)", "SDF_WPG_P3");
    private static readonly SdfValue<SdfIndex> WallpaperPmm = IndexConstant("((uint)SdfWallpaperGroup.Pmm)", "SDF_WPG_PMM");
    private static readonly SdfValue<SdfIndex> WallpaperP6m = IndexConstant("((uint)SdfWallpaperGroup.P6M)", "SDF_WPG_P6M");
    // The hash streams a lane erosion's noise reads (Pcg3dLatticeNoise's, the kernels' SDF_HASH_*): the op carries no
    // seed lane of its own, so every erosion shares one stream, decorrelated per axis.
    private static readonly SdfValue<SdfIndex> HashStreamA = IndexConstant("Pcg3dLatticeNoise.HashStreamA", "SDF_HASH_STREAM_A");
    private static readonly SdfValue<SdfIndex> HashStreamB = IndexConstant("Pcg3dLatticeNoise.HashStreamB", "SDF_HASH_STREAM_B");
    private static readonly SdfValue<SdfIndex> HashTumble = IndexConstant("Pcg3dLatticeNoise.HashTumble", "SDF_HASH_TUMBLE");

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
    // The fold plane a RepeatPolar's Shape lane (an SdfAxis) names: (Y, Z) about X, (X, Y) about Z, (X, Z) about Y; and
    // its Blend lane, the mirror flag, as a number.
    private static readonly SdfFormulaOperand<SdfIndex> PolarU = new("PolarU(instruction)", "sdfPolarU(SDF_INSTRUCTION_SHAPE(instructionHeader))");
    private static readonly SdfFormulaOperand<SdfIndex> PolarV = new("PolarV(instruction)", "sdfPolarV(SDF_INSTRUCTION_SHAPE(instructionHeader))");
    private static readonly SdfFormulaOperand<SdfScalar> PolarMirror = new("PolarMirror(instruction)", "((float)SDF_INSTRUCTION_BLEND(instructionHeader))");
    // A GaussianPush's displacement: Data0.w, Data1.w, and the float whose bits its Shape lane holds.
    private static readonly SdfFormulaOperand<SdfVector3> GaussianPushVector = new("GaussianPush(instruction)", "float3(data0.w, data1.w, asfloat(SDF_INSTRUCTION_SHAPE(instructionHeader)))");
    // The dynamic slot's lane a morph pop or a lane erosion reads, which its Data0.x names. The fixed-point reader walks
    // static fields, where no dynamic slot is selected and every lane reads zero, as the kernels' sdfFieldLane reads it there.
    private static readonly SdfFormulaOperand<SdfScalar> SlotLane = new("FixedQ4816.Zero", "sdfFieldLane(currentSlot, (uint)data0.x)");
    // The two axes of the plane a WallpaperFold's Blend lane names, as a RotatePlane's Shape lane names its own (PlaneU,
    // PlaneV).
    private static readonly SdfFormulaOperand<SdfIndex> FoldPlaneU = new("WallpaperU(instruction)", "sdfPlaneU(SDF_INSTRUCTION_BLEND(instructionHeader))");
    private static readonly SdfFormulaOperand<SdfIndex> FoldPlaneV = new("WallpaperV(instruction)", "sdfPlaneV(SDF_INSTRUCTION_BLEND(instructionHeader))");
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
    // a × b, each component reading each operand's components once.
    private static Vector3 Cross(Vector3 a, Vector3 b) =>
        Vec3((Y(a) * Z(b)) - (Z(a) * Y(b)), (Z(a) * X(b)) - (X(a) * Z(b)), (X(a) * Y(b)) - (Y(a) * X(b)));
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
    private static Condition Equal(SdfValue<SdfIndex> a, SdfValue<SdfIndex> b) => Condition.Of(SdfFormulaOp.Equal, a, b);
    private static Scalar Floor(Scalar value) => Scalar.Of(SdfFormulaOp.Floor, value);
    private static Scalar Round(Scalar value) => Scalar.Of(SdfFormulaOp.Round, value);
    private static Scalar Log2(Scalar value) => Scalar.Of(SdfFormulaOp.Log2, value);
    private static Scalar ValueNoise3(Vector3 q, SdfValue<SdfIndex> seedX, SdfValue<SdfIndex> seedY, SdfValue<SdfIndex> seedZ) =>
        Scalar.Of(SdfFormulaOp.ValueNoise3, q, seedX, seedY, seedZ);
    private static Vector3 CellJitterOffset(Vector3 cell, SdfValue<SdfIndex> seed, SdfValue<SdfIndex> flavor, Scalar amount) =>
        Vector3.Of(SdfFormulaOp.CellJitterOffset, cell, seed, flavor, amount);
    private static SdfValue<SdfRotation> CellJitterTumble(Vector3 cell, SdfValue<SdfIndex> seed, Scalar tumble) =>
        SdfValue<SdfRotation>.Of(SdfFormulaOp.CellJitterTumble, cell, seed, tumble);
    private static Scalar Smoothstep(Scalar edge0, Scalar edge1, Scalar value) => Scalar.Of(SdfFormulaOp.Smoothstep, edge0, edge1, value);
    private static Vector3 Round(Vector3 value) => Vector3.Of(SdfFormulaOp.Round, value);
    private static Vector3 Clamp(Vector3 value, Vector3 low, Vector3 high) => Vector3.Of(SdfFormulaOp.Clamp, value, low, high);
    private static Vector3 Multiply(Vector3 a, Vector3 b) => Vector3.Of(SdfFormulaOp.MultiplyComponents, a, b);
    private static Vector3 Divide(Vector3 a, Vector3 b) => Vector3.Of(SdfFormulaOp.DivideComponents, a, b);
    private static Vector3 Divide(Vector3 value, Scalar divisor) => Vector3.Of(SdfFormulaOp.Divide, value, divisor);
    private static Scalar Sin(Scalar angle) => Scalar.Of(SdfFormulaOp.Sin, angle);
    private static Vector2 SinCos(Scalar angle) => Vector2.Of(SdfFormulaOp.SinCos, angle);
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
    // The gap-form smooth minimum every soft join rounds with: min(a, b) − k·w(h), h = 1 − min(|a − b|, k)/k, over a
    // kernel w with w(0) = 0 and 0 ≤ w′ ≤ ½. Out of the band (|a − b| ≥ k) the quotient is exactly one, h exactly zero and
    // the answer min(a, b) to the raw, its gradient the nearer operand's, the far seed included; the quotient never
    // exceeds one, so it never leaves the carrier. The weights (1 − w′, w′) are a convex pair, so the slope is at most the
    // steeper operand's, and at a tie the Abs and Min duals read ½(a′ + b′) on both readers. The sag k·w(h) multiplies the
    // radius first and divides by the kernel's constant last, each factor rounded to nearest and none above its exact
    // cap, so the blend never reads above min(a, b), nor more than ⌈k·w(1)⌉ below it but by the kernel's own roundings.
    private static SdfFormula<SdfScalar> GapMinimum(string name, Func<Scalar, Scalar, Scalar> sag) => Helper(name, f => {
        var a = f.ParameterOf<SdfScalar>("a");
        var b = f.ParameterOf<SdfScalar>("b");
        var k = f.ParameterOf<SdfScalar>("k");
        var h = f.Bind("h", One - (Min(Abs(b - a), k) / k));
        f.Return(Min(a, b) - sag(k, h));
    });
    // Quadratic, w = h²/4: continuous in slope, sagging k/4.
    private static readonly SdfFormula<SdfScalar> SmoothMinimum = GapMinimum("sdfBlendSmoothMinimum", static (k, h) => ((k * h) * h) / Four);
    // Cubic, w = h³/6: continuous in curvature, sagging k/6.
    private static readonly SdfFormula<SdfScalar> CubicSmoothMinimum = GapMinimum("sdfBlendCubicSmoothMinimum", static (k, h) => (((k * h) * h) * h) / Six);
    // Circular, w = ½(1 + h − √(1 + 2h − h²)): a circular arc across the band, sagging k(1 − √½). It is read as
    // h²/((1 + h) + √(1 + 2h − h²)), the same value without the difference of two near-equal terms, so it never reads below
    // zero and keeps its relative precision near the band's edge. The root's argument stays in [1, 2] and the divisor in
    // [2, 2 + √2].
    private static readonly SdfFormula<SdfScalar> CircularSmoothMinimum = GapMinimum("sdfBlendCircularSmoothMinimum", static (k, h) =>
        ((k * h) * h) / ((One + h) + Sqrt((One + (Two * h)) - (h * h))));
    // The stairs union over its step count n: min(a, b, T(a, b)), T = ½((b − r) + a + |((b − r − a + s) mod 2s) − s|) with
    // s = r/n, the hard seam where n is under one, r is not positive or r/n rounds to no raw. T stands at or past min(a, b)
    // wherever |a − b| ≥ r, whatever its phase, so the phase's argument is held to [−2r, 2r], which holds every argument
    // the band reaches, and its quotient by the period stays within the step count.
    private static readonly SdfFormula<SdfScalar> StairsMinimum = Helper("sdfBlendStairsMinimum", static f => {
        var a = f.ParameterOf<SdfScalar>("a");
        var b = f.ParameterOf<SdfScalar>("b");
        var r = f.ParameterOf<SdfScalar>("r");
        var n = f.ParameterOf<SdfScalar>("n");
        var hard = f.Bind("hard", Min(a, b));
        f.ReturnIf(n < One, hard);
        f.ReturnIf(r <= Zero, hard);
        var s = f.Bind("s", r / n);
        f.ReturnIf(s <= Zero, hard);
        var period = f.Bind("period", s * Two);
        var span = f.Bind("span", r * Two);
        var u = f.Bind("u", b - r);
        var arg = f.Bind("arg", Clamp((u - a) + s, -span, span));
        var m = f.Bind("m", arg - (period * Floor(arg / period)));
        f.Return(Min(hard, Half * ((u + a) + Abs(m - s))));
    });

    // === Reflection-group folds =======================================================================================
    // A fold maps a point to its image in one fundamental chamber of a finite reflection group by plane reflections alone:
    // each step reflects the point across one mirror of the group when it lies on the mirror's far side, so the answer is
    // g·p for a group element g that the point's own sides choose. No angle is measured and no sector is counted, so
    // the fold reads only comparisons, dot products and multiply-adds, which both carriers and every derived reader
    // (dual, wide, affine) lower like any other formula.
    //
    // THE EXACTNESS ARGUMENT. Let S be a solid the group G maps onto itself and d its signed distance. (1) Every element
    // of G is an isometry that maps S onto S, so d(g·p) = d(p) for every g. (2) The fold answers g·p for some g, and that
    // image lies in the closed chamber C (for the dihedral fold, ⌈log₂ n⌉ halvings of the half-plane abs leaves; for the
    // polyhedral folds, the sequences the formulas name, each checked against every one of the group's chambers). (3)
    // For q and x both in C, |q − x| ≤ |q − g·x| for every g: x − g·x is a sum of C's wall normals with nonnegative
    // weights, and q lies on each wall's positive side, so q·g·x ≤ q·x. S's boundary is the orbit of its part in C, so
    // the boundary's nearest point to q is that part's nearest point, convex or not: a query exact for the boundary
    // inside C (with S's own sign) is exact for S at q, and by (1) at p. A regular polygon's or star's part in C is one
    // edge (sdfStar2D), a convex polyhedron's the faces about one vertex (ChamberDistance). Each reflection rounds once
    // per carrier operation, and a mirror's normal is a unit vector to the carrier's step, so the fold moves no point
    // by more than a few raws of its length.

    /// <summary>The conditional reflections the regular-polygon and star fold unrolls past its first: it folds the
    /// dihedral group of order 2n for every n up to 2^steps, taking ⌈log₂ n⌉ of them.</summary>
    internal const int PolygonFoldSteps = 8;
    /// <summary>The conditional reflections the polar fold unrolls past its first (see <see cref="PolygonFoldSteps"/>).</summary>
    internal const int PolarFoldSteps = 10;

    // One fold step: q reflected across the mirror through the origin with unit normal n where it lies on the side n
    // points to, q − n·(2·max(q·n, 0)). Every box carrier reads q once in the dot and again in the difference, so a chain
    // of folds would widen at every step; the box readers take the fold's exact image instead
    // (SdfFieldEvaluator.TryMirrorBox over intervals, FixedAffineForms.Mirror over forms), which they hold to this
    // expression's own roundings: the dot's and each scaled component's.
    private static SdfFormula<SdfVector2> Mirror2D(string name) => BoxRule(Helper<SdfVector2>(name, static f => {
        var q = f.ParameterOf<SdfVector2>("q");
        var n = f.ParameterOf<SdfVector2>("n");
        f.Return(q - Scale(n, Two * Max(Dot(q, n), Zero)));
    }));
    private static SdfFormula<SdfVector3> Mirror3D(string name) => BoxRule(Helper<SdfVector3>(name, static f => {
        var q = f.ParameterOf<SdfVector3>("q");
        var n = f.ParameterOf<SdfVector3>("n");
        f.Return(q - Scale(n, Two * Max(Dot(q, n), Zero)));
    }));
    // (sin, cos) of k·π/count, a mirror's angle in the dihedral group of order 2·count: a value of the instruction alone,
    // which the box readers take as the point reader's own wherever k and count each hold one value (a whole number the
    // count lane names), as a literal is its reader's own, so a fold's mirrors stand still over a box.
    private static SdfFormula<SdfVector2> DihedralSinCos(string name) => BoxRule(Helper<SdfVector2>(name, static f => {
        var k = f.ParameterOf<SdfScalar>("k");
        var count = f.ParameterOf<SdfScalar>("count");
        f.Return(SinCos((Pi * k) / count));
    }));

    // The dihedral fold of order 2·count, over p = (x, y) with angles measured from +Y toward +X: the reflection in the
    // Y axis (x → |x|) leaves the half-plane of count chambers, and each further step folds a wedge of m chambers onto its
    // first ⌈m/2⌉ by the reflection in the mirror ⌈m/2⌉·π/count from +Y (taken when the point lies past it), so the point
    // ends in the chamber between +Y and π/count. The mirror's angle is a whole number of chambers times π/count, both
    // read exactly from the count, so no mirror drifts with the count. The answer is (x, y, turn), turn = t + s/4: the
    // element's determinant s (−1 for an odd count of reflections) and its chamber turn t (an even count of π/count steps,
    // so a point at angle β ends at s·β + t), which a sector reading needs: the point's sector is −s·t/2. A box's
    // intervals can only hull the box each mirror turns over, so the fold's interval rule meets them with its own forms
    // over the box, which carry the turns as one (SdfFieldEvaluator.SdfDihedralFold2DBox and SdfPolarFold2DBox).
    private static SdfFormula<SdfVector3> DihedralFold(string name, int steps, SdfFormula<SdfVector2> sinCos, SdfFormula<SdfVector2> mirror) => BoxRule(Helper<SdfVector3>(name, f => {
        var p = f.ParameterOf<SdfVector2>("p");
        var count = f.ParameterOf<SdfScalar>("count");
        var q = f.Bind("q0", Vec2(Abs(X(p)), Y(p)));
        var turn = f.Bind("turn0", Select(X(p) < Zero, -Quarter, Quarter));
        var wedge = count;
        for (var step = 1; step <= steps; step++) {
            f.ReturnIf(wedge <= One, Vec3(X(q), Y(q), turn));
            var kept = f.Bind("kept" + step, Floor((wedge + One) * Half));
            var angle = f.Bind("angle" + step, sinCos.Call(kept, count));
            // The mirror's normal, (cos, −sin) of its angle from +Y: it points to the side the step folds away.
            var normal = f.Bind("normal" + step, Vec2(Y(angle), -X(angle)));
            var side = f.Bind("side" + step, Dot(q, normal));
            q = f.Bind("q" + step, mirror.Call(q, normal));
            // Reflecting in the mirror at k chambers takes s·β + t to 2k − (s·β + t).
            turn = f.Bind("turn" + step, Select(side > Zero, (Two * kept) - turn, turn));
            wedge = kept;
        }
        f.Return(Vec3(X(q), Y(q), turn));
    }));
    // The fold the regular polygon and the star read, and the polyhedra's mirror; the polar fold has its own (a helper is
    // emitted with each catalogue that calls it, so the two catalogues' copies take two names).
    internal static readonly SdfFormula<SdfVector2> ShapeMirror2D = Mirror2D("sdfMirror2D");
    internal static readonly SdfFormula<SdfVector3> ShapeMirror3D = Mirror3D("sdfMirror3D");
    internal static readonly SdfFormula<SdfVector2> ShapeDihedralSinCos = DihedralSinCos("sdfDihedralSinCos");
    internal static readonly SdfFormula<SdfVector3> ShapeDihedralFold = DihedralFold("sdfDihedralFold2D", PolygonFoldSteps, ShapeDihedralSinCos, ShapeMirror2D);
    internal static readonly SdfFormula<SdfVector2> PolarMirror2D = Mirror2D("sdfPolarMirror2D");
    internal static readonly SdfFormula<SdfVector2> PolarDihedralSinCos = DihedralSinCos("sdfPolarSinCos");
    internal static readonly SdfFormula<SdfVector3> PolarDihedralFold = DihedralFold("sdfPolarFold2D", PolarFoldSteps, PolarDihedralSinCos, PolarMirror2D);

    // The polyhedral groups' chambers, as the folds below leave a point: each wall's unit normal pointing into the chamber
    // (the simple roots), then each edge's unit direction (the fundamental weights: weight i lies on every wall but i's,
    // so a polyhedron's faces in the chamber take these as their normals). φ is the golden ratio.
    private const double RootThird = 0.57735026918962576;
    private const double GoldenHalf = 0.80901699437494742;
    /// <summary>The tetrahedral group's chamber x ≥ y ≥ |z| (the full symmetry of the tetrahedron with a vertex at
    /// (1, 1, 1)): its walls' normals, then its edges' directions.</summary>
    internal static readonly double[][] TetrahedralChamber = [
        [RootHalf, -RootHalf, 0.0], [0.0, RootHalf, -RootHalf], [0.0, RootHalf, RootHalf],
        [1.0, 0.0, 0.0], [RootThird, RootThird, -RootThird], [RootThird, RootThird, RootThird],
    ];
    /// <summary>The octahedral group's chamber x ≥ y ≥ z ≥ 0 (the cube's and octahedron's full symmetry, axis-aligned):
    /// its walls' normals, then its edges' directions.</summary>
    internal static readonly double[][] OctahedralChamber = [
        [RootHalf, -RootHalf, 0.0], [0.0, RootHalf, -RootHalf], [0.0, 0.0, 1.0],
        [1.0, 0.0, 0.0], [RootHalf, RootHalf, 0.0], [RootThird, RootThird, RootThird],
    ];
    /// <summary>The icosahedral group's chamber x ≥ 0, y ≥ 0, n·p ≥ 0 for n = (−1/2, −φ/2, 1/(2φ)) (the coordinate planes
    /// are mirrors; the icosahedron's vertices are the cyclic turns of (±1, 0, ±φ)): its walls' normals, then its edges'
    /// directions, (1, 0, φ), (0, 1, φ²) and (0, 0, 1) normalized.</summary>
    internal static readonly double[][] IcosahedralChamber = [
        [1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [-0.5, -GoldenHalf, 0.30901699437494742],
        [0.52573111211913361, 0.0, 0.85065080835203993], [0.0, 0.35682208977308993, 0.93417235896271570], [0.0, 0.0, 1.0],
    ];

    private static Vector3 ChamberVector(double[][] chamber, int index) =>
        Vec3(Literal(chamber[index][0]), Literal(chamber[index][1]), Literal(chamber[index][2]));
    // The chamber distance from a folded point to the polyhedron with the given vertex, over a group's chamber table.
    private static Scalar ChamberOf(Vector3 q, Vector3 vertex, double[][] chamber) => ChamberDistance.Call(q, vertex,
        ChamberVector(chamber, 0), ChamberVector(chamber, 1), ChamberVector(chamber, 2),
        ChamberVector(chamber, 3), ChamberVector(chamber, 4), ChamberVector(chamber, 5));

    // The octahedral fold: abs (the reflections in the coordinate planes), then the coordinates sorted descending (the
    // reflections in the planes x = y, y = z and x = z, each a min and max pair), leaving x ≥ y ≥ z ≥ 0.
    internal static readonly SdfFormula<SdfVector3> OctahedralFold = Helper<SdfVector3>("sdfOctahedralFold", static f => {
        var q = f.Bind("q", Abs(f.ParameterOf<SdfVector3>("p")));
        var low = f.Bind("low", Min(X(q), Y(q)));
        var high = f.Bind("high", Max(X(q), Y(q)));
        f.Return(Vec3(Max(high, Z(q)), Max(low, Min(high, Z(q))), Min(low, Z(q))));
    });
    // The tetrahedral fold: the octahedral fold's coordinates, the least negated when p has an odd count of negative
    // coordinates. The tetrahedral group is the permutations with an even count of sign changes, so an odd count needs
    // the one more change that leaves x ≥ y ≥ |z|.
    internal static readonly SdfFormula<SdfVector3> TetrahedralFold = Helper<SdfVector3>("sdfTetrahedralFold", static f => {
        var p = f.ParameterOf<SdfVector3>("p");
        var sorted = f.Bind("sorted", OctahedralFold.Call(p));
        var parity = f.Bind("parity", Select(X(p) < Zero, -One, One) * (Select(Y(p) < Zero, -One, One) * Select(Z(p) < Zero, -One, One)));
        f.Return(Vec3(X(sorted), Y(sorted), Z(sorted) * parity));
    });
    // The icosahedral fold: abs, then the reflection in the third wall, abs of x and y, the third wall, abs of x and y,
    // the third wall. Abs leaves the positive octant's fifteen chambers, and these seven steps take each of them to C.
    // Each wall step folds the point across the wall from the side its outward normal (the root turned about) points to.
    // A box's intervals can only hull the box each wall turns over, so its interval rule meets them with the fold's own
    // forms over the box, which carry the three turns as one (SdfFieldEvaluator.SdfIcosahedralFoldBox).
    internal static readonly SdfFormula<SdfVector3> IcosahedralFold = BoxRule(Helper<SdfVector3>("sdfIcosahedralFold", static f => {
        var outward = Vec3(Literal(-IcosahedralChamber[2][0]), Literal(-IcosahedralChamber[2][1]), Literal(-IcosahedralChamber[2][2]));
        var q = f.Bind("q0", Abs(f.ParameterOf<SdfVector3>("p")));
        for (var round = 1; round <= 3; round++) {
            if (round > 1) { q = f.Bind("a" + round, Vec3(Abs(X(q)), Abs(Y(q)), Z(q))); }
            q = f.Bind("q" + round, ShapeMirror3D.Call(q, outward));
        }
        f.Return(q);
    }));
    // The signed distance from q, folded into a chamber, to the convex polyhedron whose vertices are the orbit of vertex
    // (a point of the chamber): exact inside and out. Within the chamber the polyhedron is the cone at vertex bounded by
    // the three planes through it with the chamber's edge directions for normals (a plane that only touches the
    // polyhedron at an edge or at vertex is harmless), and the distance from v = q − vertex to that cone is the largest
    // of the lower bounds u·v over unit vectors u of the chamber, which the projection of v onto the chamber attains:
    // a face's normal (the edge direction), v's part across a chamber edge's two faces (v less its part along the root of
    // the third wall) where that part lies in the chamber, or v itself where v lies in the chamber. Inside, every such
    // bound reads at most the nearest face's distance, which is exact there.
    //
    // Every distance reads v once per component, so a box reader holds it at the box's own size: the part across an edge
    // is never formed (v less a multiple of a root reads v twice); its length is |v × root|, the same length for a unit
    // root, and its test against another wall's root is along that root less along this one times the two roots' cosine,
    // which only decides a selection.
    internal static readonly SdfFormula<SdfScalar> ChamberDistance = Helper("sdfChamberDistance", static f => {
        var q = f.ParameterOf<SdfVector3>("q");
        var vertex = f.ParameterOf<SdfVector3>("vertex");
        var roots = new[] { f.ParameterOf<SdfVector3>("root0"), f.ParameterOf<SdfVector3>("root1"), f.ParameterOf<SdfVector3>("root2") };
        var normals = new[] { f.ParameterOf<SdfVector3>("normal0"), f.ParameterOf<SdfVector3>("normal1"), f.ParameterOf<SdfVector3>("normal2") };
        var v = f.Bind("v", q - vertex);
        var face = f.Bind("face", Max(Dot(v, normals[0]), Max(Dot(v, normals[1]), Dot(v, normals[2]))));
        var along = new[] { f.Bind("along0", Dot(v, roots[0])), f.Bind("along1", Dot(v, roots[1])), f.Bind("along2", Dot(v, roots[2])) };
        var edges = new Scalar[3];
        for (var wall = 0; wall < 3; wall++) {
            var (first, second) = ((wall + 1) % 3, (wall + 2) % 3);
            var inFirst = (along[first] - (along[wall] * Dot(roots[wall], roots[first]))) >= Zero;
            var inSecond = (along[second] - (along[wall] * Dot(roots[wall], roots[second]))) >= Zero;
            edges[wall] = f.Bind("edge" + wall, Select(inFirst & inSecond, Length(Cross(v, roots[wall])), face));
        }
        var apex = f.Bind("apex", Select(((along[0] >= Zero) & (along[1] >= Zero)) & (along[2] >= Zero), Length(v), face));
        f.Return(Max(Max(face, apex), Max(edges[0], Max(edges[1], edges[2]))));
    });
    // The exact star polygon of n = π/an points, r its tip radius and ecs = (cos, sin) of π/m for its inner-radius control
    // m (ecs = (0, 1) is the convex regular n-gon): a tip points along +Y. The dihedral fold leaves p between the tip on +Y
    // and the notch π/n from it, which the frame below turns to the notch along +X and the tip at π/n above it, and the one
    // edge from the tip toward the notch, its parameter clamped to the edge, is the exact distance (one edge query).
    private static readonly SdfFormula<SdfScalar> Star2D = Helper("sdfStar2D", static f => {
        var p = f.ParameterOf<SdfVector2>("p");
        var r = f.ParameterOf<SdfScalar>("r");
        var an = f.ParameterOf<SdfScalar>("an");
        var ecs = f.ParameterOf<SdfVector2>("ecs");
        // The count π/an is a whole number the lane rounds no further than a raw from, and the half-sector the frame turns
        // by is the fold's own first mirror, π/n from the count, so the frame and the mirrors read one value.
        var count = f.Bind("count", Round(Pi / Max(an, Epsilon)));
        var acs = f.Bind("acs", ShapeDihedralSinCos.Call(One, count));
        var folded = f.Bind("folded", ShapeDihedralFold.Call(p, count));
        var q = f.Bind("q", Vec2((X(folded) * X(acs)) + (Y(folded) * Y(acs)), (Y(folded) * X(acs)) - (X(folded) * Y(acs))) - Scale(Vec2(Y(acs), X(acs)), r));
        // The edge leaves the tip along −ecs for a parameter up to h. Within that span the residual q + ecs·t is q's part
        // across ecs, whose signed length is (ey, −ex)·q (ey > 0 for every m from two up): read so, q is read once, where
        // q + ecs·clamp(−q·ecs, …) reads it in the dot and again in the sum, and a box reader would widen it twice. Past
        // either end of the span the clamp holds one value and the residual reads q once.
        var span = f.Bind("span", (r * X(acs)) / Max(Y(ecs), Epsilon));
        var t = f.Bind("t", -Dot(q, ecs));
        var e = f.Bind("e", q + Scale(ecs, Clamp(t, Zero, span)));
        var l = f.Bind("l", Length(e));
        f.Return(Select((Zero < t) & (t < span), (Y(ecs) * X(q)) - (X(ecs) * Y(q)), Select(X(e) < Zero, -l, Select(X(e) > Zero, l, Zero))));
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
    // The regular polygon and the star (SdfShapeType.RegularPolygon, SdfShapeType.Star): the star polygon over its
    // reflection fold, the polygon baking the sharpness pair (0, 1). Data1.z holds the pair's sine, so neither bevels an
    // extrude's caps.
    internal static readonly SdfFormula<SdfScalar> PolygonStar = Lifted("sdfPolygonStar", static f => {
        var radius = f.Input("radius", Data0X);
        var halfSector = f.Input("halfSector", Data0Y);
        var sharpness = Vec2(f.Input("sharpnessCos", Data0Z), f.Input("sharpnessSin", Data1Z));
        return (point => Star2D.Call(point, radius, halfSector, sharpness), Zero);
    });
    // With q = |p| · min(r) / r, d = (Σ q_i^e)^(1/e) - min(r): exactly 1-Lipschitz for every radius and every e >= 1
    // (SdfProgramBuilder.Superellipsoid's remarks hold the proof). e = 2, every ellipsoid, takes the pow-free scaled L2
    // gauge. The norm is factored as m · (Σ (q_i/m)^e)^(1/e) with m = max(q): every power's argument stays in [0, 1]
    // and the sum in [1, 3], where the plain sum reaches float infinity at |p|/r ~ 1e5 for e = 8 and saturates Q48.16
    // at |p|/r ~ 60, collapsing a far field to a few radii.
    //
    // The gauge reads the distance scaled by min(r) / r along each axis, so off a long axis it reads a small share of the
    // true distance (a shape 18 radii long and 0.9 thick reads 1 m at 20 m off its tip). Every exponent's solid lies in
    // the box of its radii, so the box's exact distance is a second 1-Lipschitz lower bound on the distance outside.
    // Inside the solid the box reads at least as deep as the solid's own depth (its boundary lies outside the solid's),
    // so there the greater of the two is the gauge. The field is that greater: the same zero set and sign, 1-Lipschitz,
    // a conservative distance outside, and the box's true distance wherever the gauge reads less.
    internal static readonly SdfFormula<SdfScalar> Superellipsoid = Shape("sdfSuperellipsoid", static f => {
        var p = f.Input("p", Point);
        var radii = f.Input("radii", Data0Xyz);
        var inverseRadii = f.Input("inverseRadii", Data1Yzw);
        var exponent = f.Input("exponent", Data0W);
        var minRadius = f.Bind("minRadius", Min(X(radii), Min(Y(radii), Z(radii))));
        var absolute = f.Bind("absolute", Abs(p));
        var box = f.Bind("box", BoxDistance.Call(absolute - radii));
        var q = f.Bind("q", Vec3(ScaledRatio(X(absolute), minRadius, X(radii), X(inverseRadii)),
            ScaledRatio(Y(absolute), minRadius, Y(radii), Y(inverseRadii)),
            ScaledRatio(Z(absolute), minRadius, Z(radii), Z(inverseRadii))));
        f.ReturnIf(Equal(exponent, Two), Max(Length(q) - minRadius, box));
        var m = f.Bind("m", Max(X(q), Max(Y(q), Z(q))));
        f.ReturnIf(m <= Zero, Max(-minRadius, box));
        var ux = f.Bind("ux", Power(X(q) / m, exponent));
        var uy = f.Bind("uy", Power(Y(q) / m, exponent));
        var uz = f.Bind("uz", Power(Z(q) / m, exponent));
        var norm = f.Bind("norm", m * Power((ux + uy) + uz, One / exponent));
        f.ReturnIf((Two < exponent) & (exponent <= Literal(SuperellipsoidClampedExponent)), Max(ClampSuperellipsoidNorm.Call(norm, Length(q), exponent) - minRadius, box));
        f.Return(Max(norm - minRadius, box));
    });
    // A convex polyhedron (SdfShapeType.Polyhedron): the point folded by its group (Data1.y, the first label of the
    // group's Coxeter diagram: 3, 4 or 5), then the chamber distance to the faces about its vertex (Data0.yzw), less the
    // edge rounding (Data1.w) the builder has eroded the vertex by. Data0.x is the bounding radius, which only the local
    // bound reads. Each group is a guard on an instruction lane, so a reader folds by its own group alone.
    internal static readonly SdfFormula<SdfScalar> Polyhedron = Shape("sdfPolyhedron", static f => {
        var p = f.Input("p", Point);
        var vertex = f.Bind("vertex", Vec3(f.Input("vertexX", Data0Y), f.Input("vertexY", Data0Z), f.Input("vertexZ", Data0W)));
        var group = f.Input("group", Data1Y);
        var rounding = f.Input("rounding", Data1W);
        f.ReturnIf(group < Literal(3.5), ChamberOf(TetrahedralFold.Call(p), vertex, TetrahedralChamber) - rounding);
        f.ReturnIf(group < Literal(4.5), ChamberOf(OctahedralFold.Call(p), vertex, OctahedralChamber) - rounding);
        f.Return(ChamberOf(IcosahedralFold.Call(p), vertex, IcosahedralChamber) - rounding);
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

    // === Material winners =============================================================================================
    // Whether the candidate's material replaces the running field's. Each compare is strict, so the incumbent keeps a
    // tie: a scoped shape resting on the ground is a locus of ties. A role's winner is the nearer operand in its polarity
    // frame: the nearer for a union, the farther for an intersection, the cut for a subtraction.
    internal static readonly SdfFormula<SdfCondition> NearerWins = Winner("sdfNearerWins", static (current, candidate, _) => candidate < current);
    internal static readonly SdfFormula<SdfCondition> FartherWins = Winner("sdfFartherWins", static (current, candidate, _) => candidate > current);
    internal static readonly SdfFormula<SdfCondition> CutWins = Winner("sdfCutWins", static (current, candidate, _) => -candidate > current);
    // A morph hands the material over at its midpoint.
    internal static readonly SdfFormula<SdfCondition> WeightWins = Helper<SdfCondition>("sdfWeightWins", static f =>
        f.Return(f.Input("weight", PopOperand) >= Half));
    // A composition that is the candidate's alone shows the candidate's material everywhere.
    internal static readonly SdfFormula<SdfCondition> AlwaysWins = Winner("sdfAlwaysWins", static (_, _, _) => Equal(One, One));
    // A morph pop's weight: its lane's place between the two bounds.
    internal static readonly SdfFormula<SdfScalar> MorphWeight = Helper("sdfMorphWeight", static f => {
        var lane = f.Input("lane", SlotLane);
        var from = f.Input("from", Data0Y);
        var to = f.Input("to", Data0Z);
        f.Return(Clamp((lane - from) / (to - from), Zero, One));
    });

    // === Blends =======================================================================================================
    // A blend is a role and a seam profile (SdfSeamProfile, SdfBlendRole): each profile's union form H(x, y) is written
    // once below, and every cell's formula is the role's polarity of it, σa·H(σa·current, σb·candidate), generated by
    // BlendCells. A form reads its radius through SmoothK (floored at SmoothRadiusMin) or Plain (floored at zero); the
    // field graph admits a zero radius on a join as its hard role (SdfFieldBlends.ZeroRadiusFormOf). Each profile's
    // declared properties are the claims SdfFieldBlends derives every facet from; the profile law checks them against the
    // fixed-point and dual readers.

    private static readonly SdfSeamProfile[] SeamProfiles = [
        new() {
            Name = "", Summary = "with a hard seam", Kind = SdfSeamKind.Join,
            Cells = [(SdfBlendRole.Union, 0), (SdfBlendRole.Intersection, 3), (SdfBlendRole.Subtraction, 2)],
            Form = static (f, x, y, _) => Min(x, y),
            Radius = SdfSeamRadius.None, Lipschitz = SdfBlendLipschitzAction.Maximum,
            Reach = new(Above: 0), Lower = new(Depth: 0, Run: 0), Upper = new(Rise: null), Monotone = true,
        },
        new() {
            Name = "Smooth", Summary = "rounded by the quadratic smooth minimum over the blend radius, sagging a quarter of it", Kind = SdfSeamKind.Join,
            Cells = [(SdfBlendRole.Union, 1), (SdfBlendRole.Intersection, 5), (SdfBlendRole.Subtraction, 6)],
            Form = static (f, x, y, _) => SmoothMinimum.Call(x, y, SmoothK(f)),
            Radius = SdfSeamRadius.Smooth, Feature = SdfSeamFeature.Arc, Kernel = SdfSmoothKind.Quadratic, Lipschitz = SdfBlendLipschitzAction.Maximum,
            Reach = new(Above: 1), Lower = new(Depth: 0.25, Run: 1), Upper = new(Rise: null), Monotone = true,
            Depth = 0.25, Halo = 1, Allowance = (9, 17),
        },
        new() {
            Name = "CubicSmooth", Summary = "rounded by the cubic smooth minimum over the blend radius, continuous in curvature and sagging a sixth of it", Kind = SdfSeamKind.Join,
            Cells = [(SdfBlendRole.Union, 17), (SdfBlendRole.Intersection, 18), (SdfBlendRole.Subtraction, 19)],
            Form = static (f, x, y, _) => CubicSmoothMinimum.Call(x, y, SmoothK(f)),
            Radius = SdfSeamRadius.Smooth, Feature = SdfSeamFeature.Arc, Kernel = SdfSmoothKind.Cubic, Lipschitz = SdfBlendLipschitzAction.Maximum,
            Reach = new(Above: 1), Lower = new(Depth: 1.0 / 6.0, Run: 1), Upper = new(Rise: null), Monotone = true,
            Depth = 1.0 / 6.0, Halo = 1, Allowance = (9, 17),
        },
        new() {
            Name = "CircularSmooth", Summary = "rounded by the circular smooth minimum over the blend radius, an arc across the band sagging 1 − √½ of it", Kind = SdfSeamKind.Join,
            Cells = [(SdfBlendRole.Union, 20), (SdfBlendRole.Intersection, 21), (SdfBlendRole.Subtraction, 22)],
            Form = static (f, x, y, _) => CircularSmoothMinimum.Call(x, y, SmoothK(f)),
            Radius = SdfSeamRadius.Smooth, Feature = SdfSeamFeature.Arc, Kernel = SdfSmoothKind.Circular, Lipschitz = SdfBlendLipschitzAction.Maximum,
            Reach = new(Above: 1), Lower = new(Depth: CircularDepth, Run: 1), Upper = new(Rise: null), Monotone = true,
            Depth = CircularDepth, Halo = 1, Allowance = (9, 15),
        },
        new() {
            Name = "Chamfer", Summary = "bevelled by a 45° plane the blend radius across the seam", Kind = SdfSeamKind.Join,
            Cells = [(SdfBlendRole.Union, 7), (SdfBlendRole.Intersection, 8), (SdfBlendRole.Subtraction, 9)],
            Form = static (f, x, y, _) => Min(Min(x, y), ((x + y) - Plain(f)) * SqrtHalf),
            Radius = SdfSeamRadius.Plain, Feature = SdfSeamFeature.Face, Lipschitz = SdfBlendLipschitzAction.Chamfer,
            Reach = new(Above: 1, Floor: 1), Upper = new(Rise: null), Monotone = true,
            Depth = 0.5, Halo = ChamferHalo, Allowance = (1, 0),
        },
        new() {
            Name = "Round", Summary = "filleted by a quarter circle of the blend radius, exact where the surfaces meet square", Kind = SdfSeamKind.Join,
            Cells = [(SdfBlendRole.Union, 23), (SdfBlendRole.Intersection, 24), (SdfBlendRole.Subtraction, 25)],
            // The lesser operand leads the max, so where it ties the radius the answer and its gradient are that operand's.
            Form = static (f, x, y, _) => {
                var r = Plain(f);
                return Max(Min(x, y), r) - Length(Vec2(Max(r - x, Zero), Max(r - y, Zero)));
            },
            Radius = SdfSeamRadius.Plain, Feature = SdfSeamFeature.Arc, Lipschitz = SdfBlendLipschitzAction.RoundSeam,
            Reach = new(Above: 0, Floor: 1), Upper = new(Rise: null), Monotone = true,
            Depth = CircularDepth, Halo = 1, Allowance = (1, 0),
        },
        new() {
            Name = "Stairs", Summary = "stepped across the blend radius in a scope's step count of continuous stairs", Kind = SdfSeamKind.Join,
            Cells = [(SdfBlendRole.Union, 15), (SdfBlendRole.Intersection, 26), (SdfBlendRole.Subtraction, 16)],
            Form = static (f, x, y, _) => StairsMinimum.Call(x, y, Plain(f), f.Formula.Input("steps", PopOperand)),
            Radius = SdfSeamRadius.Plain, Feature = SdfSeamFeature.Step, Lipschitz = SdfBlendLipschitzAction.Maximum, Operand = SdfBlendOperand.Steps,
            Reach = new(Above: 1), Lower = new(Depth: 0.5, Run: 1), Upper = new(Rise: null),
            Depth = 0.5, Halo = 1, Allowance = (2, 0),
        },
        new() {
            Name = "Groove", Summary = "with a round channel of the blend radius cut along the seam, measured in field units so its width follows the angle the surfaces meet at", Kind = SdfSeamKind.Feature,
            Cells = [(SdfBlendRole.Union, 10), (SdfBlendRole.Intersection, 27), (SdfBlendRole.Subtraction, 13)],
            Form = static (f, x, y, flipped) => flipped
                ? Min(Min(x, y), Length(Vec2(x, y)) - Plain(f))
                : Max(Min(x, y), Plain(f) - Length(Vec2(x, y))),
            Radius = SdfSeamRadius.Plain, Feature = SdfSeamFeature.Arc, Lipschitz = SdfBlendLipschitzAction.RoundSeam,
            Reach = new(Above: 0, Mirror: 1), FlippedReach = new(Above: 1), Lower = new(Depth: 0, Run: 0), Upper = new(Rise: null),
            Halo = 1, Allowance = (1, 0),
        },
        new() {
            Name = "Pipe", Summary = "with a round bead of the blend radius laid along the seam, measured in field units so its width follows the angle the surfaces meet at", Kind = SdfSeamKind.Feature,
            Cells = [(SdfBlendRole.Union, 11), (SdfBlendRole.Intersection, 28), (SdfBlendRole.Subtraction, 14)],
            Form = static (f, x, y, flipped) => flipped
                ? Max(Min(x, y), Plain(f) - Length(Vec2(x, y)))
                : Min(Min(x, y), Length(Vec2(x, y)) - Plain(f)),
            Radius = SdfSeamRadius.Plain, Feature = SdfSeamFeature.Arc, Lipschitz = SdfBlendLipschitzAction.RoundSeam,
            Reach = new(Above: 1), FlippedReach = new(Above: 0, Mirror: 1), Lower = new(Depth: 1, Run: 1), Upper = new(Rise: 1),
            Depth = 1, Halo = SilverRatio, Allowance = (1, 0),
        },
        new() {
            Name = "Square", Kind = SdfSeamKind.Guide,
            Summary = "raising a square rib the blend radius tall and twice it wide on the running field's solid, along the candidate's surface",
            CutSummary = "cutting a square channel the blend radius deep and twice it wide into the running field's solid, along the candidate's surface",
            Cells = [(SdfBlendRole.Union, 29), (SdfBlendRole.Subtraction, 30)],
            Section = static (f, x, y) => Max(x - Plain(f), Abs(y) - Plain(f)),
            Radius = SdfSeamRadius.Plain, Feature = SdfSeamFeature.Face, Lipschitz = SdfBlendLipschitzAction.Maximum, Winner = SdfSeamWinner.Section,
            Reach = new(Above: 1), Lower = new(Depth: 1, Run: 1), Upper = new(Rise: null),
            Depth = 1, Halo = 1,
        },
        new() {
            Name = "Vee", Kind = SdfSeamKind.Guide,
            Summary = "raising a 45° ridge the blend radius tall on the running field's solid, along the candidate's surface",
            CutSummary = "engraving a 45° V groove the blend radius deep into the running field's solid, along the candidate's surface",
            Cells = [(SdfBlendRole.Union, 31), (SdfBlendRole.Subtraction, 32)],
            // The ridge's 45° faces, and at least the height above its apex: the ridge lies within r of the subject, so
            // x − r bounds the distance to it, and far from the ridge the section reads that exact height rather than a
            // multiple of √½ (which the carriers round differently), and at r = 0 the subject exactly.
            Section = static (f, x, y) => Max(((x - Plain(f)) + Abs(y)) * SqrtHalf, x - Plain(f)),
            Radius = SdfSeamRadius.Plain, Feature = SdfSeamFeature.Face, Lipschitz = SdfBlendLipschitzAction.Chamfer, Winner = SdfSeamWinner.Section,
            Reach = new(Above: 1, Floor: 1), Lower = new(Depth: RootHalf, Run: SilverRatio), Upper = new(Rise: null),
            Depth = 0.5, Halo = ChamferHalo, Allowance = (1, 0),
        },
        new() {
            Name = "Tube", Summary = "The seam alone: a round tube of the blend radius where the two surfaces meet, in the candidate's material, keeping neither solid", Kind = SdfSeamKind.Single,
            Cells = [(SdfBlendRole.Union, 33)],
            Form = static (f, x, y, _) => Length(Vec2(x, y)) - Plain(f),
            Radius = SdfSeamRadius.Plain, Feature = SdfSeamFeature.Arc, Lipschitz = SdfBlendLipschitzAction.RoundSeam, Winner = SdfSeamWinner.Always,
            Lower = new(Depth: 1, Run: 1), Depth = 1, Halo = 1, KeepsSubject = false, Allowance = (1, 0),
        },
        new() {
            Name = "Xor", Summary = "Keeps each solid where the other is not: the union less the overlap", Kind = SdfSeamKind.Single,
            Cells = [(SdfBlendRole.Union, 4)],
            Form = static (f, x, y, _) => Max(Min(x, y), -Max(x, y)),
            Radius = SdfSeamRadius.None, Lipschitz = SdfBlendLipschitzAction.Maximum,
            Reach = new(Above: 0, Mirror: 0), Lower = new(Depth: 0, Run: 0),
        },
        new() {
            Name = "Morph", Summary = "A scope pop's morph: the saved field at weight zero and the scope's field at weight one, each to the raw, the weight its lane's place between two bounds", Kind = SdfSeamKind.Single,
            Cells = [(SdfBlendRole.Union, 12)],
            Form = static (f, x, y, _) => {
                var weight = f.Formula.Input("weight", PopOperand);
                return ((One - weight) * x) + (weight * y);
            },
            Radius = SdfSeamRadius.None, Lipschitz = SdfBlendLipschitzAction.Maximum, Operand = SdfBlendOperand.Weight, Winner = SdfSeamWinner.Weight,
            Lower = new(Depth: 0, Run: 0), KeepsSubject = false, Allowance = (2, 0),
        },
    ];

    // 1 − √½, the circular kernel's and the round seam's depth in radii.
    private const double CircularDepth = 0.29289321881345254;
    // The chamfer's halo, (2 + √2)/2 radii: where its bevel plane stops sagging below the hard seam at a tie.
    private const double ChamferHalo = 1.7071067811865475;
    // 1 + √2 radii: the pipe's halo, where its bead stops reading below the hard seam at a tie, and the V ridge's run.
    private const double SilverRatio = 2.414213562373095;
    // √½ radii, the V ridge's depth: its section reads at least the lesser operand less this.
    private const double RootHalf = 0.7071067811865476;

    // Every SdfBlendOp value, in profile order: its role's polarity of its profile's form, its winner and its operand.
    internal static readonly SdfBlendCell[] BlendCells = [.. SeamProfiles.SelectMany(static profile => profile.Cells.Select(cell => BlendCellOf(profile: profile, role: cell.Role, id: cell.Id)))];

    private static SdfBlendCell BlendCellOf(SdfSeamProfile profile, SdfBlendRole role, int id) {
        var name = (profile.Kind == SdfSeamKind.Single) ? profile.Name : (profile.Name + role);
        // The complement frame: a negative outer sign, which a seam feature's form reads.
        var flipped = (role != SdfBlendRole.Union);
        var formula = Blend("sdfBlend" + name, (f, current, candidate) => {
            var x = flipped ? -current : current;
            var y = (role == SdfBlendRole.Intersection) ? -candidate : candidate;
            var h = (profile.Section is { } section) ? Min(x, section(f, x, y)) : profile.Form!(f, x, y, flipped);
            return flipped ? -h : h;
        });
        // A guide's section wins where it is the answer: below the subject in the polarity frame.
        var winner = profile.Winner switch {
            SdfSeamWinner.Section => Helper<SdfCondition>("sdfWins" + name, f => {
                var current = f.Input("current", Current);
                var candidate = f.Input("candidate", Candidate);
                var x = flipped ? -current : current;
                f.Return(profile.Section!(new BlendRadius(f), x, candidate) < x);
            }),
            SdfSeamWinner.Always => AlwaysWins,
            SdfSeamWinner.Weight => WeightWins,
            _ => role switch {
                SdfBlendRole.Union => NearerWins,
                SdfBlendRole.Intersection => FartherWins,
                _ => CutWins,
            },
        };
        var summary = (profile.Kind == SdfSeamKind.Single)
            ? profile.Summary + "."
            : $"The {role.ToString().ToLowerInvariant()} {(((role == SdfBlendRole.Subtraction) && (profile.CutSummary is { } cut)) ? cut : profile.Summary)}.{RoleNote(role: role)}";

        return new SdfBlendCell(
            Name: name, Id: id, Summary: summary, Profile: profile, Role: role, Formula: formula, Winner: winner,
            Operand: ((profile.Operand == SdfBlendOperand.Weight) ? MorphWeight : null), HandsSlot: (role == SdfBlendRole.Union)
        );
    }

    // What an author must know of a role whatever its seam: an intersection's operand is everything accumulated so far, and
    // a subtraction's distance is exact only where its subject is the nearest surface.
    private static string RoleNote(SdfBlendRole role) => role switch {
        SdfBlendRole.Intersection => " It intersects everything accumulated so far, not the preceding shape alone.",
        SdfBlendRole.Subtraction => " Its distance is exact only where the subject is the nearest surface: inside the carved void a contact query reads the carved-away face, so a carve reaches past every point a body can.",
        _ => "",
    };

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
    // A polar repeat (SdfOp.RepeatPolar): the plane (u, v) folded by the dihedral group of its count, angles measured from
    // u toward v, so the sector about u holds every point. A mirrored repeat keeps the chamber image (the kaleidoscope,
    // its angle |a| within the sector); a plain one reflects an odd reflection count's image back across the sector's
    // bisector, which leaves the image under the turn by whole sectors (its angle within [−π/count, π/count]).
    internal static readonly SdfFormula<SdfVector3> RepeatPolarPoint = PointMap("sdfRepeatPolarPoint", static (f, p) => {
        var u = f.Input("u", PolarU);
        var v = f.Input("v", PolarV);
        var folded = f.Bind("folded", PolarDihedralFold.Call(Vec2(Component(p, v), Component(p, u)), f.Input("count", Data0Z)));
        var turn = f.Bind("turn", Z(folded));
        var across = f.Bind("across", Select((f.Input("mirror", PolarMirror) < Half) & ((turn - Round(turn)) < Zero), -X(folded), X(folded)));
        return WithComponent(WithComponent(p, u, Y(folded)), v, across);
    });
    // A polar repeat's sector, which strides its material (the fold's material key): the fold's turn holds the chamber
    // turn t and the determinant s as t + s/4, and a point at angle β from u ends at s·β + t·π/count, so it lies in sector
    // −s·t/2, wrapped into [0, count). t is even and the quotient's fraction at least 1/count, so every step is exact.
    internal static readonly SdfFormula<SdfScalar> RepeatPolarKey = Helper("sdfRepeatPolarKey", static f => {
        var p = f.Input("p", Point);
        var u = f.Input("u", PolarU);
        var v = f.Input("v", PolarV);
        var count = f.Input("count", Data0Z);
        var turn = f.Bind("turn", Z(PolarDihedralFold.Call(Vec2(Component(p, v), Component(p, u)), count)));
        var steps = f.Bind("steps", Round(turn));
        var sector = f.Bind("sector", Select(turn > steps, -steps, steps) * Half);
        f.Return(sector - (count * Floor(sector / count)));
    });
    // A twist or bend (SdfOp.RotatePlane): the plane (u, v) turned into the domain by the angle rate·(p_driver - offset),
    // (u, v) to (c·u + s·v, c·v - s·u).
    internal static readonly SdfFormula<SdfVector3> RotatePlanePoint = PointMap("sdfRotatePlanePoint", static (f, p) => {
        var u = f.Input("u", PlaneU);
        var v = f.Input("v", PlaneV);
        var angle = f.Bind("angle", f.Input("rate", Data0X) * (Component(p, f.Input("driver", BlendLane)) - f.Input("offset", Data0Y)));
        var sinCos = f.Bind("sinCos", SinCos(angle));
        var s = X(sinCos);
        var c = Y(sinCos);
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

    // === The render reading's folds and the lane erosion ==============================================================
    // Render-only ops (SdfFieldReading.Render): the renderer draws them and no contact field reads them, so none has a
    // wide form (RenderOnly). A fold that strides materials writes the stride at each reader's walk, its own channel
    // (mapCore's parityMaterialDelta), from the cell its key formula names, read at the point before the fold.

    // A whole number's parity, 0 or 1. Exact on both readers for every index the lattice holds: a float at or past 2²⁴ is
    // even, the parity the kernels read there.
    private static readonly SdfFormula<SdfScalar> WallpaperParity = Helper("sdfWallpaperParity", static f => {
        var index = f.ParameterOf<SdfScalar>("index");
        f.Return(index - (Two * Floor(index * Half)));
    });
    // The square lattice's cell: the nearest lattice point's index on each axis, clamped to the fold's whole-number limit.
    private static readonly SdfFormula<SdfVector2> WallpaperSquareIndex = Helper<SdfVector2>("sdfWallpaperSquareIndex", static f => {
        var q = f.ParameterOf<SdfVector2>("q");
        var inverseCell = f.ParameterOf<SdfVector2>("inverseCell");
        var limit = f.ParameterOf<SdfVector2>("limit");
        f.Return(Vec2(Clamp(Round(X(q) * X(inverseCell)), -X(limit), X(limit)), Clamp(Round(Y(q) * Y(inverseCell)), -Y(limit), Y(limit))));
    });
    // The square groups' isometry of a cell about its centre. The rectangle kaleidoscope (PMM) mirrors both axes. The
    // square one (P4M) turns each cell by the quarter-turns its index's parities key, (y − x − 2xy) mod 4 with x and y the
    // parities, so the turns compose about the cell corners, then mirrors the turned point across the cell's diagonal.
    private static readonly SdfFormula<SdfVector2> WallpaperSquareFold = Helper<SdfVector2>("sdfWallpaperSquareFold", static f => {
        var q = f.ParameterOf<SdfVector2>("q");
        var group = f.ParameterOf<SdfIndex>("group");
        var cell = f.ParameterOf<SdfVector2>("cell");
        var inverseCell = f.ParameterOf<SdfVector2>("inverseCell");
        var limit = f.ParameterOf<SdfVector2>("limit");
        var index = f.Bind("index", WallpaperSquareIndex.Call(q, inverseCell, limit));
        var rx = f.Bind("rx", X(q) - (X(cell) * X(index)));
        var ry = f.Bind("ry", Y(q) - (Y(cell) * Y(index)));
        f.ReturnIf(Equal(group, WallpaperPmm), Vec2(Abs(rx), Abs(ry)));
        var parityX = f.Bind("parityX", WallpaperParity.Call(X(index)));
        var parityY = f.Bind("parityY", WallpaperParity.Call(Y(index)));
        // A half-turn where the X index is odd, then a quarter-turn where the two parities differ.
        var halfTurn = f.Bind("halfTurn", parityX > Half);
        var quarterTurn = f.Bind("quarterTurn", Abs(parityX - parityY) > Half);
        var hx = f.Bind("hx", Select(halfTurn, -rx, rx));
        var hy = f.Bind("hy", Select(halfTurn, -ry, ry));
        var tx = f.Bind("tx", Select(quarterTurn, -hy, hx));
        var ty = f.Bind("ty", Select(quarterTurn, hx, hy));
        var mirrored = f.Bind("mirrored", ty > tx);
        f.Return(Vec2(Select(mirrored, ty, tx), Select(mirrored, tx, ty)));
    });
    // A fold-plane point as the hex lattice reads it: held to SdfWallpaperFold.MaximumHexCoordinate on each axis, past
    // which the kernels' axial sums leave float's finite range. A clamp leaves no two points farther apart, so the fold
    // stays continuous; no fixed-point coordinate reaches the bound.
    private static readonly SdfFormula<SdfVector2> WallpaperHexPoint = Helper<SdfVector2>("sdfWallpaperHexPoint", static f => {
        var q = f.ParameterOf<SdfVector2>("q");
        f.Return(Vec2(Clamp(X(q), -HexCoordinateMax, HexCoordinateMax), Clamp(Y(q), -HexCoordinateMax, HexCoordinateMax)));
    });
    // The hex lattice's cell: the cube-rounded axial coordinates (a, b) of the nearest lattice point. Each of the three
    // axial coordinates rounds, and the one that rounded farthest is restored from the other two, so the three sum to zero.
    private static readonly SdfFormula<SdfVector2> WallpaperHexIndex = Helper<SdfVector2>("sdfWallpaperHexIndex", static f => {
        var q = f.ParameterOf<SdfVector2>("q");
        var inversePitch = f.ParameterOf<SdfVector2>("inversePitch");
        var axialB = f.Bind("axialB", Y(q) * Y(inversePitch));
        var axialA = f.Bind("axialA", (X(q) * X(inversePitch)) - (Half * axialB));
        var axialC = f.Bind("axialC", -(axialA + axialB));
        var roundedA = f.Bind("roundedA", Round(axialA));
        var roundedB = f.Bind("roundedB", Round(axialB));
        var roundedC = f.Bind("roundedC", Round(axialC));
        var errorA = f.Bind("errorA", Abs(roundedA - axialA));
        var errorB = f.Bind("errorB", Abs(roundedB - axialB));
        var errorC = f.Bind("errorC", Abs(roundedC - axialC));
        var restoreA = f.Bind("restoreA", (errorA > errorB) & (errorA > errorC));
        f.Return(Vec2(
            Select(restoreA, -(roundedB + roundedC), roundedA),
            Select(restoreA, roundedB, Select(errorB > errorC, -(roundedA + roundedC), roundedB))
        ));
    });
    // The hex kaleidoscopes' isometry of a cell about its centre, conditional reflections alone, so the fold is
    // continuous: the mirrors through the hex corners for both (P3M1, P6M), and those through its edge midpoints for P6M.
    private static readonly SdfFormula<SdfVector2> WallpaperHexFold = Helper<SdfVector2>("sdfWallpaperHexFold", static f => {
        var q = f.ParameterOf<SdfVector2>("q");
        var group = f.ParameterOf<SdfIndex>("group");
        var pitch = f.ParameterOf<SdfScalar>("pitch");
        var inversePitch = f.ParameterOf<SdfVector2>("inversePitch");
        var index = f.Bind("index", WallpaperHexIndex.Call(q, inversePitch));
        var rx = f.Bind("rx", X(q) - ((X(index) + (Half * Y(index))) * pitch));
        var ry = f.Bind("ry", Y(q) - ((Y(index) * HalfSqrt3) * pitch));
        var edges = f.Bind("edges", Equal(group, WallpaperP6m));
        // The horizontal edge mirror and the vertical corner mirror.
        var y1 = f.Bind("y1", Select(edges & (ry < Zero), -ry, ry));
        var x1 = f.Bind("x1", Abs(rx));
        // The 60° edge mirror, then the horizontal one again.
        var edgeTurn = f.Bind("edgeTurn", edges & (((x1 * -HalfSqrt3) + (y1 * Half)) > Zero));
        var x2 = f.Bind("x2", Select(edgeTurn, (-(Half * x1)) + (HalfSqrt3 * y1), x1));
        var y2 = f.Bind("y2", Select(edgeTurn, (HalfSqrt3 * x1) + (Half * y1), y1));
        var y3 = f.Bind("y3", Select(edges & (y2 < Zero), -y2, y2));
        // The 30° corner mirror, then the vertical one again.
        var cornerTurn = f.Bind("cornerTurn", ((x2 * -Half) + (y3 * HalfSqrt3)) < Zero);
        var x4 = f.Bind("x4", Select(cornerTurn, (Half * x2) + (HalfSqrt3 * y3), x2));
        var y4 = f.Bind("y4", Select(cornerTurn, (HalfSqrt3 * x2) - (Half * y3), y3));
        f.Return(Vec2(Abs(x4), y4));
    });
    // A hex cell's colour in the lattice's 3-colouring, (a − b) mod 3, which every corner meets once.
    private static readonly SdfFormula<SdfScalar> WallpaperHexKey = Helper("sdfWallpaperHexKey", static f => {
        var index = f.ParameterOf<SdfVector2>("index");
        var difference = f.Bind("difference", X(index) - Y(index));
        f.Return(difference - (Three * Floor(difference / Three)));
    });
    // The fold-plane point folded onto its cell: the hex lattice's fold for the hex groups, the square lattice's otherwise.
    private static readonly SdfFormula<SdfVector2> WallpaperFoldPlane = Helper<SdfVector2>("sdfWallpaperFoldPlane", static f => {
        var q = f.ParameterOf<SdfVector2>("q");
        var group = f.ParameterOf<SdfIndex>("group");
        var cell = f.ParameterOf<SdfVector2>("cell");
        var inverseCell = f.ParameterOf<SdfVector2>("inverseCell");
        var limit = f.ParameterOf<SdfVector2>("limit");
        f.ReturnIf(group >= WallpaperP3, WallpaperHexFold.Call(WallpaperHexPoint.Call(q), group, X(cell), inverseCell));
        f.Return(WallpaperSquareFold.Call(q, group, cell, inverseCell, limit));
    });
    // A wallpaper fold (SdfOp.WallpaperFold) of the four groups a program folds through, whose every cell wall and in-cell
    // seam is a mirror (SdfWallpaperFold.IsContinuous: PMM, P4M, P3M1, P6M): the point in the plane its Blend lane names
    // reduced to its lattice cell and folded by the group's isometry of that cell, every step a reflection, so the field
    // keeps its distances and its gradient turns with the point. The other groups' folds jump, are refused at program
    // build, and are stated by SdfWallpaperFold.Fold alone; this formula reads any of them as the lattice's kaleidoscope.
    internal static readonly SdfFormula<SdfVector3> WallpaperFoldPoint = RenderOnly(PointMap("sdfWallpaperFoldPoint", static (f, p) => {
        var (u, v, group, cell, inverseCell, limit) = WallpaperLanes(f);
        // Bound first: the affine reader holds no component at an axis a lane names, so it declines here.
        var q = f.Bind("q", Vec2(Component(p, u), Component(p, v)));
        var folded = f.Bind("folded", WallpaperFoldPlane.Call(q, group, cell, inverseCell, limit));
        return WithComponent(WithComponent(p, u, X(folded)), v, Y(folded));
    }));
    // The key a wallpaper fold's material stride multiplies: a square cell's parity, the XOR of its index's parities, or a
    // hex cell's colour.
    internal static readonly SdfFormula<SdfScalar> WallpaperFoldKey = RenderOnly(Helper("sdfWallpaperFoldKey", static f => {
        var p = f.Input("p", Point);
        var (u, v, group, _, inverseCell, limit) = WallpaperLanes(f);
        var q = f.Bind("q", Vec2(Component(p, u), Component(p, v)));
        f.ReturnIf(group >= WallpaperP3, WallpaperHexKey.Call(WallpaperHexIndex.Call(WallpaperHexPoint.Call(q), inverseCell)));
        var index = f.Bind("index", WallpaperSquareIndex.Call(q, inverseCell, limit));
        f.Return(Abs(WallpaperParity.Call(X(index)) - WallpaperParity.Call(Y(index))));
    }));

    // A log sphere's shell (SdfOp.LogSphere): the nearest shell index along log r at density 1/w, the radius floored so
    // the origin's logarithm stays finite.
    private static readonly SdfFormula<SdfScalar> LogSphereShell = Helper("sdfLogSphereShell", static f => {
        var radius = f.ParameterOf<SdfScalar>("radius");
        var density = f.ParameterOf<SdfScalar>("density");
        f.Return(Round((Log2(Max(radius, LogSphereMinRadius)) * Ln2) * density));
    });
    // A shell's Cartesian scale, e^(shell·w), the factor its fold shrinks space by.
    private static readonly SdfFormula<SdfScalar> LogSphereScale = Helper("sdfLogSphereScale", static f => {
        var shell = f.ParameterOf<SdfScalar>("shell");
        var logCell = f.ParameterOf<SdfScalar>("logCell");
        f.Return(Exp2((shell * logCell) * Log2E));
    });
    // A log-spherical fold: every shell scaled onto the prototype shell, then spun about Z by the shell's twist. Within a
    // shell the fold is a similarity, so the shell is constant there and the dual readers read the radius detached; the
    // scale's correction rides the distance factor (LogSphereDistance).
    internal static readonly SdfFormula<SdfVector3> LogSpherePoint = RenderOnly(PointMap("sdfLogSpherePoint", static (f, p) => {
        var logCell = f.Input("logCell", Data0X);
        var twist = f.Input("twist", Data0Y);
        var density = f.Input("density", Data0Z);
        var shell = f.Bind("shell", LogSphereShell.Call(Detach(Length(p)), density));
        var folded = f.Bind("folded", Divide(p, LogSphereScale.Call(shell, logCell)));
        var spin = f.Bind("spin", SinCos(shell * twist));
        var s = X(spin);
        var c = Y(spin);
        return Vec3((c * X(folded)) - (s * Y(folded)), (s * X(folded)) + (c * Y(folded)), Z(folded));
    }));
    // The factor a log sphere's shapes read their distances through: its shell's scale, which undoes the shrink, read at
    // the point before the fold.
    internal static readonly SdfFormula<SdfScalar> LogSphereDistance = RenderOnly(Helper("sdfLogSphereDistance", static f => {
        var distanceScale = f.Input("distanceScale", DistanceScale);
        var p = f.Input("p", Point);
        var logCell = f.Input("logCell", Data0X);
        var density = f.Input("density", Data0Z);
        f.Return(distanceScale * LogSphereScale.Call(LogSphereShell.Call(Length(p), density), logCell));
    }));

    // A cell jitter (SdfOp.CellJitter): the Repeat fold, then the cell's hashed displacement in the Blend lane's noise
    // flavour and, where the tumble is positive, its hashed turn. Both are isometries constant within the cell, so the
    // point's Jacobian is the fold's, turned with the tumble.
    internal static readonly SdfFormula<SdfVector3> CellJitterPoint = RenderOnly(PointMap("sdfCellJitterPoint", static (f, p) => {
        var spacing = f.Input("spacing", Data0Xyz);
        var inverseSpacing = f.Input("inverseSpacing", Data1Xyz);
        var amount = f.Input("amount", Data0W);
        var tumble = f.Input("tumble", Data1W);
        var seed = f.Input("seed", ShapeLane);
        var flavor = f.Input("flavor", BlendLane);
        var cell = f.Bind("cell", RepeatCell.Call(p, inverseSpacing));
        var jittered = f.Bind("jittered", RepeatResidual.Call(p, spacing, cell) - CellJitterOffset(cell, seed, flavor, amount));
        f.ReturnIf(tumble <= Zero, jittered);
        return RotateInverse(jittered, CellJitterTumble(cell, seed, tumble));
    }));

    // A lane erosion's fraction (SdfOp.LaneErode): the lane's place between its two bounds, held to [0, 1].
    private static readonly SdfFormula<SdfScalar> LaneErodeFraction = Helper("sdfLaneErodeFraction", static f => {
        var lane = f.ParameterOf<SdfScalar>("lane");
        var from = f.ParameterOf<SdfScalar>("from");
        var to = f.ParameterOf<SdfScalar>("to");
        f.Return(Clamp((lane - from) / (to - from), Zero, One));
    });
    // Whether a lane erosion skips the shape after it: its fraction has reached one.
    internal static readonly SdfFormula<SdfCondition> LaneErodeSkips = RenderOnly(Helper<SdfCondition>("sdfLaneErodeSkips", static f =>
        f.Return(LaneErodeFraction.Call(f.Input("lane", SlotLane), f.Input("from", Data0Y), f.Input("to", Data0Z)) >= One)));
    // The erosion the shape after a lane erosion takes, in world units: its fraction moved by the value noise at its point
    // (a ragged front, the noise's share largest mid-window and zero at either end), held to [0, 1], times the shape's
    // reach; zero where the shape is skipped.
    internal static readonly SdfFormula<SdfScalar> LaneErodeAmount = RenderOnly(Helper("sdfLaneErodeAmount", static f => {
        var p = f.Input("p", Point);
        var t = f.Bind("t", LaneErodeFraction.Call(f.Input("lane", SlotLane), f.Input("from", Data0Y), f.Input("to", Data0Z)));
        var frequency = f.Input("frequency", Data0W);
        var reach = f.Input("reach", Data1X);
        f.ReturnIf(t >= One, Zero);
        var front = f.Bind("front", Half + (Half * ValueNoise3(Scale(p, frequency), HashStreamA, HashStreamB, HashTumble)));
        f.Return(Clamp(t + (((front - Half) * LaneErodeRaggedAmount) * ((Four * t) * (One - t))), Zero, One) * reach);
    }));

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
    // A render-only op's formula, which the wide reader does not lower (SdfFormula.Widens).
    private static SdfFormula<T> RenderOnly<T>(SdfFormula<T> formula) where T : struct, ISdfFormulaType {
        formula.MarkRenderOnly();
        return formula;
    }
    // A helper whose box readers call the evaluator's rule for it (SdfFormula.MarkBoxRule).
    private static SdfFormula<T> BoxRule<T>(SdfFormula<T> formula) where T : struct, ISdfFormulaType {
        formula.MarkBoxRule();
        return formula;
    }
    // A wallpaper fold's lanes (SdfOp.WallpaperFold), declared in this order: the two axes of the plane its Blend lane
    // names, its group (the Shape lane), its cell (Data0.xy), the cell's exact reciprocals (Data0.zw) and its whole-number
    // limit (Data1.xy).
    private static (SdfValue<SdfIndex> U, SdfValue<SdfIndex> V, SdfValue<SdfIndex> Group, Vector2 Cell, Vector2 InverseCell, Vector2 Limit) WallpaperLanes(SdfFormula f) => (
        f.Input("u", FoldPlaneU),
        f.Input("v", FoldPlaneV),
        f.Input("group", ShapeLane),
        Vec2(f.Input("cellX", Data0X), f.Input("cellY", Data0Y)),
        Vec2(f.Input("inverseCellX", Data0Z), f.Input("inverseCellY", Data0W)),
        Vec2(f.Input("limitX", Data1X), f.Input("limitY", Data1Y))
    );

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
    // through SmoothK or Plain, which bind the floored radius once.
    private static SdfFormula<SdfScalar> Blend(string name, Func<BlendRadius, Scalar, Scalar, Scalar> compose) {
        var f = new SdfFormula<SdfScalar>(name);
        var current = f.Input("current", Current);
        var candidate = f.Input("candidate", Candidate);
        f.Return(compose(new BlendRadius(f), current, candidate));
        return f;
    }

    private static Scalar SmoothK(BlendRadius radius) => radius.Floored("k", SmoothRadiusMin);
    private static Scalar Plain(BlendRadius radius) => radius.Floored("r", Zero);

    // The blend's radius operand, declared and floored on first use.
    internal sealed class BlendRadius(SdfFormula formula) {
        private Scalar? m_floored;

        internal SdfFormula Formula => formula;

        internal Scalar Floored(string name, Scalar floor) {
            if (m_floored is { } bound) { return bound; }
            var radius = formula.Input("smoothRadius", SmoothRadius);
            m_floored = formula.Bind(name, Max(radius, floor));
            return m_floored.Value;
        }
    }
}
