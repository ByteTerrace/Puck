namespace Puck.SignedDistance;

// What an op does to the point walk. Map and MapScaled move the point by the op's shared formula (MapScaled also scales
// the distances read through it by its distance formula). Fold also selects an integer cell or side. EditField edits
// the running distance. RenderWarp is a render-only fold, which may also stride the walk's materials or scale its
// distances (SdfFieldEvaluator.RenderWarpPoint), and LaneErode sets the erosion of the shape after it.
internal enum SdfPointAction : byte {
    ResetPoint,
    Translate,
    Rotate,
    Scale,
    Map,
    Fold,
    MapScaled,
    RenderWarp,
    LaneErode,
    EditField,
    WeightedRelief,
    Identity,
    PushField,
    PopField,
    ShapeBlend,
    Unsupported,
}

internal enum SdfIntervalAction : byte {
    ResetPoint,
    Translate,
    Rotate,
    Scale,
    Fold,
    Warp,
    RenderWarp,
    LaneErode,
    EditField,
    RenderEditField,
    WeightedRelief,
    Identity,
    PushField,
    PopField,
    ShapeBlend,
    Unsupported,
}

// A fold's and a field edit's box rule: Lowered is the op's formula's own interval lowering, which the generator refuses
// for an op whose formula has none; the rest are hand-written rules (Elongate's encloses at the box's corners, tighter than
// its formula's lowering, and CellDisplace's cell noise has no interval lowering).
internal enum SdfIntervalFoldAction {
    Lowered,
    Elongate,
    Unsupported,
}

internal enum SdfIntervalFieldEditAction {
    Lowered,
    CellDisplace,
    Unsupported,
}

internal enum SdfRenderWarpAction {
    RepeatPolar,
    WallpaperFold,
    LogSphere,
    CellJitter,
    Unsupported,
}

internal enum SdfRenderWarpBoundsAction {
    Shear,
    GaussianPush,
    DomainWarp,
    RepeatPolar,
    WallpaperFold,
    LogSphere,
    Unbounded,
}

internal enum SdfFieldStructureAction {
    ShapeBlend,
    PushField,
    PopField,
    Other,
}

internal enum SdfDeferredScopeAction {
    PopField,
    ShapeBlend,
    DisruptsScope,
    Ignore,
}

internal enum SdfCullChainAction {
    Allowed,
    PushField,
    PopField,
    ShapeBlend,
    Relief,
    Disable,
}

internal enum SdfCullInstancesAction {
    PushField,
    PopField,
    ShapeBlend,
    EditsField,
    Ignore,
}

internal enum SdfCertificateChainAction {
    Identity,
    Translate,
    Rotate,
    Scale,
    ShapeBlend,
    Unknown,
}

internal enum SdfCertificateAction {
    Sphere,
    Box,
    Cylinder,
    Torus,
    Capsule,
    Superellipsoid,
    Trapezoid,
    Sweep,
    Unavailable,
}

// The fixed-point point reader: the entry's generated formula, or a hand-written escape.
internal enum SdfShapePointAction : byte {
    Formula,
    PolygonStar,
    ConvexPolygon,
    Path,
    Glyph,
    SampledRegion,
    Unsupported,
}

// The box walk's interval rule for a shape: Lowered is the shared formula's own interval lowering (SdfFormula's interval
// reader), which the generator refuses for an entry whose formula has none; every other member is a hand-written rule, kept
// where the formula reads a node the lowering has no rule for or where the lowering would enclose loosely.
internal enum SdfShapeIntervalAction : byte {
    Lowered,
    PolygonStar,
    Glyph,
    SampledRegion,
    LiftedWithCap,
    Trapezoid,
    Superellipsoid,
    Sweep,
    Path,
    ConvexPolygon,
    Entire,
}

// The hand-written profile a lifted shape's hand-written rule reads (SdfShapeIntervalAction.LiftedWithCap and the rest).
internal enum SdfProfileIntervalAction {
    Ellipse,
    Trapezoid,
    ConvexPolygon,
    Unsupported,
}

internal enum SdfAdmissionAction {
    Zero,
    Translate,
    Rotate,
    Scale,
    TransformDynamic,
    RotatePlane,
    Elongate,
    ShapeBlend,
    Repeat,
    RepeatLimited,
    Onion,
    Dilate,
    WallpaperFold,
    LogSphere,
    CellJitter,
    RepeatPolar,
    Displacement,
    SymmetryPlane,
    PopField,
    NoiseDisplace,
    AxialProfile,
    Shear,
    GaussianPush,
    LaneErode,
    CellDisplace,
    ReliefRow,
    Unknown,
}

internal enum SdfPopAdmissionAction {
    Morph,
    Stairs,
    Radius,
}

internal enum SdfReliefRowAdmissionAction {
    Band,
    Pose,
    Primitive,
    Unknown,
}

internal enum SdfShapeAdmissionAction {
    Box,
    Capsule,
    Sphere,
    Torus,
    Cylinder,
    Plane,
    Vesica,
    Rectangle,
    RegularPolygon,
    Star,
    RoundCone,
    Trapezoid,
    Ellipse,
    Glyph,
    SampledRegion,
    Superellipsoid,
    ConvexPolygon,
    Sweep,
    Path,
    Unknown,
}

internal enum SdfReliefPointFactorAction {
    ResetPoint,
    Scale,
    DomainWarp,
    GaussianPush,
    Identity,
    NoGlobalBound,
    SampleRelief,
    Unsupported,
}

internal enum SdfStepScaleBinderAction {
    PushField,
    PopField,
    ShapeBlend,
    Relief,
    Ignore,
}

internal enum SdfCompositionLipschitzAction {
    ShapeBlend,
    PushField,
    Displace,
    NoiseDisplace,
    CellDisplace,
    PopField,
    Ignore,
}

internal enum SdfChainLipschitzAction {
    Scale,
    Translate,
    RotatePlane,
    ShapeBlend,
    LogSphere,
    CellJitter,
    DomainWarp,
    LaneErode,
    AxialProfile,
    Shear,
    GaussianPush,
    Ignore,
}

internal enum SdfSkipSphereAction {
    ResetPoint,
    Translate,
    Rotate,
    Scale,
    TransformDynamic,
    ShapeBlend,
    ScopeBoundary,
    Ignore,
    Disable,
}

internal enum SdfDistanceGainAction {
    ResetPoint,
    Identity,
    Scale,
    PushField,
    ShapeBlend,
    PopField,
    Uncertified,
}

internal enum SdfShapeDistanceGainAction {
    Superellipsoid,
    Uncertified,
    FromLocalBound,
}

internal enum SdfRigidPlanAction {
    ResetPoint,
    Fold,
    Translate,
    Rotate,
    TransformDynamic,
    Scale,
    ShapeBlend,
    PushField,
    PopField,
    Refuse,
}

internal enum SdfScopeClampAction {
    PushField,
    ShapeBlend,
    PopField,
    Ignore,
}

internal enum SdfWarpBoundAction {
    GaussianPush,
    Shear,
    AxialProfile,
    Ignore,
}

internal enum SdfLocalBoundAction {
    Sweep,
    Box,
    Capsule,
    Sphere,
    Torus,
    Cylinder,
    Vesica,
    RoundedRectangle,
    ChamferedRectangle,
    RegularPolygon,
    Trapezoid,
    Ellipse,
    RoundCone,
    SampledRegion,
    Path,
    ConvexPolygon,
    Unbounded,
}

internal enum SdfScopeReachAction {
    Data0X,
    Data0W,
    Data0Y,
    HalfData0Y,
    None,
}

internal enum SdfUnboundedFoldAction {
    Unbounded,
    RepeatLimit,
    WallpaperLimit,
    Bounded,
}


internal enum SdfPartShapeAction { Inline, Polygon, Unshared }
