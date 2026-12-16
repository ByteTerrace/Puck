using Puck.Abstractions.Documents;
using System.Text.Json;
using System.Text.Json.Serialization;
using Puck.Abstractions.Collections;
using Puck.Assets.Documents;
using Puck.SignedDistance;

namespace Puck.World.Authoring;

/// <summary>One palette entry on the wire (mirrors <see cref="SdfMaterial"/> with document-doctrine nullability).</summary>
/// <param name="Color">The base color as <c>#RRGGBB</c> (see <see cref="Puck.Maths.HexColor"/>).</param>
/// <param name="Emissive">The emissive luminance, in nits, the colour tints (null = 0 — optional members are nullable and
/// normalized at load).</param>
/// <param name="Specular">The specular strength (null = the material default).</param>
/// <param name="Roughness">The GGX roughness in [0, 1] (null = <see cref="SdfMaterial.DefaultRoughness"/>) — see
/// <see cref="SdfMaterial"/> for the roughness-floor formula. A document still spelling <c>shininess</c> is an
/// unmapped member and is refused.</param>
/// <param name="Sheen">The fresnel edge-lift strength in [0, 1] (null = 0 — no lift) — see
/// <see cref="SdfMaterial"/>.</param>
/// <param name="Metal">The metalness in [0, 1] (null = 0 — dielectric) — see <see cref="SdfMaterial"/>.</param>
/// <param name="Coat">The clearcoat strength in [0, 1] (null = 0 — no coat) — see <see cref="SdfMaterial"/>.</param>
/// <param name="Weathering">Optional generic coverage and reveal surfaces.</param>
/// <param name="Wrap">The wrap-lighting share in [0, 1] (null = 0 — the plain Lambert term) — see
/// <see cref="SdfMaterial.Wrap"/>.</param>
/// <param name="Soften">The shading-normal broadening in [0, 1] (null = 0 — no broadening) — see
/// <see cref="SdfMaterial.Soften"/>.</param>
/// <param name="Fill">The fill tint as <c>#RRGGBB</c> or a state binding (null = black — no fill) — see
/// <see cref="SdfMaterial.Fill"/>.</param>
/// <param name="Inset">Optional refractive paint layer.</param>
/// <param name="Bleed">The color multiplying outgoing indirect reflectance and emission, as #RRGGBB or a state
/// binding; null means white.</param>
/// <param name="Receive">The finite nonnegative gain on received indirect light; null means one.</param>
/// <param name="Paints">Up to <see cref="CreationDocument.MaxPalettePaints"/> paints, each drawn over the one
/// before; null or empty paints none.</param>
/// <param name="EmissiveLane">The render lane whose saturated value scales <paramref name="Emissive"/> at shading
/// time: 0 to 3 an inhabited body's own look lanes (a placement without them reads zero), 4 to 7 the world's
/// <c>render.lanes</c> (<see cref="SdfLanes"/>). Null keeps the emissive static.</param>
/// <param name="Glass">The slot's glass (<see cref="PaletteGlassDocument"/>), whose tint is <paramref name="Color"/>
/// and whose frost is <paramref name="Roughness"/>; null keeps the slot opaque.</param>
/// <param name="Styled">The slot's own shade style (<see cref="ShadeStyleDocument"/>, on unless it says
/// <c>enabled: false</c>, which keeps the slot continuous); null shades the slot with the world's default style
/// (<c>render.styled</c>).</param>
/// <param name="StyleSelect">The slot's styles chosen live by a state cell (<see cref="PaletteStyleSelectDocument"/>),
/// whose case replaces <paramref name="Styled"/> while the cell names one; null keeps <paramref name="Styled"/>.</param>
/// <param name="Flow">The slot's flow layer (<see cref="PaletteFlowDocument"/>): shading that moves along an authored
/// flow over still geometry; null moves nothing.</param>
/// <param name="Shade">The slot's shade program (<see cref="ShadeReference"/>), or null for the world's default.</param>
/// <param name="CastsShadow">Whether the slot's shapes cast shadows (null = true). A shape whose every slot says false
/// casts none (<see cref="SdfMaterial.CastsNoShadow"/>): a body that stands between the surfaces and its own light, a
/// star's ball or a lamp's bulb, lights them instead of shadowing them.</param>
/// <param name="EmissiveAdaptation">The share, in [0, 1], of the viewing eye's adaptation the slot's emission follows as
/// it is seen (null = 0, a lamp's emission): one shows the colour at display white under every exposure, as a display's
/// face reads the same by day and by night. The light the slot casts follows the same share (see
/// <see cref="SdfMaterial.EmissiveAdaptation"/>).</param>
/// <param name="Open">Whether a creation attached to this one may define the slot outright
/// (<see cref="PaletteAttachDocument.Define"/>): the values here draw while no attachment does. Null or false keeps the
/// slot the creation's own, so an attachment can add paints to it but never replace it.</param>
public sealed record PaletteEntryDocument(
    [property: DocumentText("a color literal")] string Color,
    [property: DocumentUnit("nit")] float? Emissive,
    float? Specular,
    float? Roughness,
    float? Sheen = null,
    float? Metal = null,
    float? Coat = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PaletteWeatheringDocument? Weathering = null,
    float? Wrap = null,
    float? Soften = null,
    [property: DocumentText("a color literal")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Fill = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PaletteInsetDocument? Inset = null,
    [property: DocumentText("a color literal")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Bleed = null,
    float? Receive = null,
    IReadOnlyList<PalettePaintDocument>? Paints = null,
    [property: DocumentRenderLane]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? EmissiveLane = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PaletteGlassDocument? Glass = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShadeStyleDocument? Styled = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PaletteStyleSelectDocument? StyleSelect = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PaletteFlowDocument? Flow = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShadeReference? Shade = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? CastsShadow = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? EmissiveAdaptation = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Open = null
) {
    /// <summary>Gets up to <see cref="CreationDocument.MaxPalettePaints"/> paints, each drawn over the one before; null or
    /// empty paints none. The list is owned (a lattice field's material sits in a cached state row).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PalettePaintDocument>? Paints { get => field; init => field = OwnedLists.Freeze(items: value); } = OwnedLists.Freeze(items: Paints);
    /// <summary>Gets whether the slot is glass.</summary>
    [JsonIgnore]
    public bool IsGlass => (Glass is not null);
}
/// <summary>The persisted form of a placed shape. <see cref="Position"/> and
/// <see cref="Rotation"/> are in the creation's frame, the engine's own (+Y up, −Z the creation's front, +X its right), and
/// <see cref="Scale"/> is the primitive's size directly: see <see cref="CreationGeometry"/>'s unit table.</summary>
/// <param name="Id">The shape's stable id.</param>
/// <param name="Name">The optional player-given name, authored literally or through a containing world's Text state cell.</param>
/// <param name="Type">The primitive.</param>
/// <param name="Position">The shape's position, in the creation's frame.</param>
/// <param name="Rotation">The orientation.</param>
/// <param name="Scale">The per-axis scale — the primitive's size (see <see cref="CreationGeometry"/>).</param>
/// <param name="Material">The palette slot (null = 0).</param>
/// <param name="Blend">The blend op name (null = Union).</param>
/// <param name="Smooth">The smooth-blend radius (null = 0): a number, or a <c>state.&lt;row&gt;[.&lt;key&gt;]</c> reference, so a blend's softness follows a cell and each write re-emits and rebakes the groups the shape sits in. Read it through <see cref="SmoothRadius"/>, which clamps a live value to <see cref="MaxSmooth"/>.</param>
/// <param name="Group">The composition group (null = ungrouped).</param>
/// <param name="Twist">The shape's local twist rate (null = 0).</param>
/// <param name="Bend">The shape's local bend rate about Y (null = 0).</param>
/// <param name="Dilate">The shape's inflation radius (null = 0).</param>
/// <param name="Onion">The shape's shell thickness (null = 0, solid).</param>
/// <param name="Domain">The ordered SDF VM domain operators (<see cref="ShapeDomainOp"/>) applied to the shape's
/// point in creation space, before its own translate/rotate/scale (null = none). Every op the copy expansion covers
/// reaches contact as well as render; <c>wallpaper</c> does not expand, and a solid placement carrying one is refused
/// at validation.</param>
/// <param name="Swings">The driver-fed rotations this shape rides (<see cref="ShapeSwingDocument"/>), any number (null =
/// none), composed in the order written.</param>
/// <param name="Slides">The driver-fed translations this shape rides (<see cref="ShapeSlideDocument"/>), any number
/// (null = none). Applied after every swing, along the authored axis.
/// <para>Both facets are presentation-only — composed onto the shape's per-frame dynamic transform and read nowhere
/// else, so the SDF program, the colliders, the solid field, and simulation state are all blind to them. A shape
/// carrying <paramref name="Domain"/> rides its own slot packed with its <paramref name="Parent"/> chain's rigid
/// delta (the identity with no parent), leaving nowhere for its OWN swing/slide to compose, so they are refused
/// alongside a domain list at validation.</para></param>
/// <param name="Parent">The <see cref="Name"/> of the shape this one hangs from (null = the creation root): the
/// parent's animated motion carries this shape and its own pivots with it, so a forearm swung at the elbow also rides
/// the upper arm's swing at the shoulder. The parent must be declared earlier in <c>shapes</c> (so a chain resolves
/// in one pass and can never cycle); presentation-only on the same terms as the swings it composes with.</param>
/// <param name="Joint">The point this shape turns about (null = the pivot of its first swing, or its own position when
/// it has neither): an effector's solve turns a bone about it (<see cref="CreationRig.Joint"/>). In the creation's frame,
/// like every other point here. It changes no pose on its own.</param>
/// <param name="Taper">Only for Prism: top width divided by bottom width, finite in [0, 1].
/// Null uses 0.5; zero makes a triangular profile and one a rectangular profile. Scale holds bottom half-width,
/// half-height and extrusion half-depth. Rotate the prism to reverse its taper.</param>
/// <param name="Profile">Optional Prism cross-section controls. Null uses a trapezoid; other profiles expose
/// rounded rectangles, polygons, and ellipses with flat extruded caps.</param>
/// <param name="Lift">Only for Prism: how the XY profile becomes a solid. Null or <c>extrude</c> sweeps it along
/// local Z to <c>scale.z</c>. <c>revolve</c> sweeps it about the local Y axis with <c>scale.z</c> as the radial
/// offset — zero gives a solid of revolution (a cowl, a boot cuff, a pauldron dome), a positive offset a ring.
/// Renderable for every profile; a solid placement refuses it, because both contact compilers read a per-axis-scaled
/// local box and a revolve reads <c>scale.z</c> as an offset rather than an extent.</param>
/// <param name="Rounding">Only for Box, Prism, Cylinder and Cone: the edge-rounding radius in the creation's own
/// units, finite and non-negative. The profile (and, for an extruded prism, its half-depth) insets by it and the field
/// offsets back out, so the shape keeps its authored extent and its edges fillet; a Box without it is sharp, so boxes
/// that touch meet as one solid, and a solid placement collides as the same rounded or sharp box. Refused by name past
/// <see cref="SdfSolidGeometry.MaxRounding"/>.</param>
/// <param name="Panel">The shape's second-material inset face region (null = none) — see
/// <see cref="ShapePanelDocument"/>. Render-only; refused by name on a <see cref="SdfSolidPrimitive.Plane"/>, on a
/// shape carrying <see cref="Domain"/> ops or a non-zero <see cref="Group"/>, and on a creation that otherwise needs
/// its own field scope.</param>
/// <param name="Chamfer">Only for Box, Cylinder and Prism (an extruded prism only — a revolve has no cap seam to
/// bevel): the 45-degree edge-chamfer radius in the creation's own units, finite and non-negative. Refused by name
/// past <see cref="SdfSolidGeometry.MaxChamfer"/>, and refused by name alongside a nonzero <see cref="Rounding"/> on
/// the same shape.</param>
/// <param name="Trims">The shape's second-material surface bands against other, earlier-declared shapes (null =
/// none), at most <see cref="ShapeTrimDocument.MaxTrims"/> — see <see cref="ShapeTrimDocument"/>. Render-only, like
/// <see cref="Panel"/>; refused by name on a shape carrying <see cref="Domain"/> ops, a non-zero
/// <see cref="Group"/>, or on a creation that otherwise needs its own field scope.</param>
/// <param name="Detail">Whether this shape is a detail shape (null = false): excluded from contact (it never carves the
/// contact field or the collider) while the baked frame samples it like any other shape, so a seam (a thin
/// subtraction) or a rivet (a small union, its own material) bakes into the mesh and paints its footprint through the
/// bake's point-sampled materials. Refused by name alongside <see cref="Panel"/> or <see cref="Trims"/> on the same
/// shape.</param>
/// <param name="Flare">The shape's radial flare warp (null = none) — see <see cref="ShapeFlareDocument"/>. Admitted
/// on every primitive; applies to the shape's own local point after <see cref="Twist"/>/<see cref="Bend"/>, in that
/// order (twist, then bend, then flare), before the primitive's own scale. Render-only, like
/// <see cref="Twist"/>/<see cref="Bend"/>.</param>
/// <param name="Exponent">Only for <see cref="SdfSolidPrimitive.Superellipsoid"/>: the generalizing exponent, finite
/// in [<see cref="SdfProgramBuilder.MinSuperellipsoidExponent"/>, <see cref="SdfProgramBuilder.MaxSuperellipsoidExponent"/>]
/// (null = <see cref="SdfProgramBuilder.MinSuperellipsoidExponent"/>, the ellipsoid limit — an unauthored
/// Superellipsoid is a plain ellipsoid).</param>
/// <param name="Bumps">The shape's Gaussian domain-push bumps (null = none), at most
/// <see cref="ShapeBumpDocument.MaxBumps"/> — see <see cref="ShapeBumpDocument"/>. Applied to the shape's own local
/// point after <see cref="Shear"/>, before the primitive's own scale. Render-only, like
/// <see cref="Twist"/>/<see cref="Bend"/>/<see cref="Flare"/>.</param>
/// <param name="Shear">A polynomial point shear with explicit target and driver axes.</param>
/// <param name="Curve">The shape's swept-curve geometry (null = none) — see <see cref="ShapeCurveDocument"/>.
/// Admitted only, and required, on <see cref="SdfSolidPrimitive.Sweep"/> (refused elsewhere, by name; a Sweep with
/// no curve is refused, by name); refused alongside <see cref="Panel"/>, <see cref="Trims"/>, <see cref="Flare"/>,
/// <see cref="Shear"/>, <see cref="Bumps"/>, or <see cref="Domain"/> on the same shape.</param>
/// <param name="Erode">The shape's per-instance lane-driven erosion (null = none) — see
/// <see cref="ShapeErodeDocument"/>. Admitted on every primitive; its reach is this shape's own
/// <see cref="SdfSolidGeometry.Reach(SdfSolidPrimitive, System.Numerics.Vector3, SdfLift)"/>, so it needs no
/// separate authored magnitude.</param>
/// <param name="Cells">Shape-local cellular relief, evaluated after geometry within its own field scope.</param>
/// <param name="Warp">The shape's cross-coupled sinusoidal domain warp (null = none) — see
/// <see cref="ShapeWarpDocument"/>. Applied to the shape's own local point after <see cref="Bumps"/>, before
/// <see cref="Elongate"/>. Render-only.</param>
/// <param name="Displace">The shape's geometric relief (null = none) — see <see cref="ShapeDisplaceDocument"/>. Added to
/// the shape's own field inside its own scope. Render-only.</param>
/// <param name="Elongate">The half-extents the primitive's cross-section is swept over, creation units (null = none):
/// <see cref="SdfProgramBuilder.Elongate"/>, the capsule-from-sphere operator, applied last to the shape's own local
/// point. Each component is clamped to [0, <see cref="MaxElongate"/>]. Render-only.</param>
/// <param name="Steps">Only with a stairs <see cref="Blend"/> (<see cref="SdfBlendOp.StairsUnion"/>,
/// <see cref="SdfBlendOp.StairsIntersection"/>, <see cref="SdfBlendOp.StairsSubtraction"/>): the steps the seam takes
/// over the blend radius <see cref="Smooth"/>, in [1, <see cref="ShapeScope.MaxSteps"/>] (null =
/// <see cref="ShapeScope.DefaultSteps"/>).</param>
/// <param name="Morph">Only with a <see cref="SdfBlendOp.Morph"/> <see cref="Blend"/>, and required by it: the lane
/// and range the morph runs over — see <see cref="ShapeMorphDocument"/>.</param>
/// <param name="LightsAs">How the shape's surface lights its surroundings with what its material shows (null = it lights
/// nothing): <see cref="ShapeLightForm.Face"/> lights from a box's face (its local +Z). The light is the
/// mean of the material's painted albedo times its emissive over the face, so a console's interface or a marquee's
/// lettering lights the room in its own colours, and the shape keeps its material and paints.</param>
/// <param name="Piece">The shape as a separable piece (null = not one) — see <see cref="ShapePieceDocument"/>: it owns a
/// transform slot of its own that follows its parent's motion exactly (<see cref="CreationRigWriters.Piece"/>), so it and
/// the shapes hanging from it mesh once and come off as one rigid part. A form played in pieces flies only a creation's
/// pieces when it declares any, layer by layer, and draws everything else whole: armour comes off a body without the body
/// coming apart.</param>
/// <param name="Polyhedron">Only for <see cref="SdfSolidPrimitive.Polyhedron"/>: the exact convex polyhedron
/// (<see cref="SdfPolyhedron"/>) drawn and collated (null = <see cref="SdfPolyhedron.Tetrahedron"/>).</param>
public sealed record ShapeDocument(
    int Id,
    DocumentIdentifier? Name,
    SdfSolidPrimitive Type,
    [property: DocumentUnit("m")] DocumentVector3 Position,
    DocumentQuaternion Rotation,
    [property: DocumentUnit("m")] DocumentVector3 Scale,
    int? Material,
    SdfBlendOp? Blend,
    DocumentScalar? Smooth,
    int? Group,
    float? Twist = null,
    float? Onion = null,
    float? Bend = null,
    float? Dilate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ShapeDomainOp>? Domain = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ShapeSwingDocument>? Swings = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ShapeSlideDocument>? Slides = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Parent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentVector3? Joint = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Taper = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SdfPrismProfile? Profile = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SdfLift? Lift = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Rounding = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShapePanelDocument? Panel = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Chamfer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ShapeTrimDocument>? Trims = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Detail = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShapeFlareDocument? Flare = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Exponent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ShapeBumpDocument>? Bumps = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShapeShearDocument? Shear = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShapeCurveDocument? Curve = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShapeErodeDocument? Erode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShapeCellsDocument? Cells = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShapeWarpDocument? Warp = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShapeDisplaceDocument? Displace = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentVector3? Elongate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Steps = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShapeMorphDocument? Morph = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShapeLightForm? LightsAs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShapePieceDocument? Piece = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SdfPolyhedron? Polyhedron = null
) {
    /// <summary>Gets the document names of the members whose zero is the member omitted: a zero
    /// <see cref="Chamfer"/> or <see cref="Rounding"/> shapes nothing, so canonical form never writes one.</summary>
    public static IReadOnlyList<string> ZeroIsAbsent { get; } = ["chamfer", "rounding"];

    /// <summary>Gets the smooth-blend radius as it is now: <see cref="Smooth"/> read live when a cell binds it, in
    /// [0, <see cref="MaxSmooth"/>], zero when it is unauthored or not finite. The one door every consumer reads the
    /// radius through, so a bound value is clamped as an authored one is, wherever it is read.</summary>
    [JsonIgnore]
    public float SmoothRadius => ((Smooth?.Value is { } radius) && float.IsFinite(f: radius))
        ? Math.Clamp(value: radius, min: 0f, max: MaxSmooth)
        : 0f;
    /// <summary>Gets the blend the field composes the shape by: <see cref="Blend"/>, a union when unauthored, at its
    /// hard operator when its radius is a literal zero (<see cref="SdfFieldBlends.ZeroRadiusFormOf"/>), as the field
    /// graph admits it. A radius a state cell binds keeps the authored blend, since the cell can move it off zero after
    /// the document is admitted. Every decision an emitter takes from a shape's blend (a scope, a group bound) reads
    /// this, so a zero radius spells the hard blend there too.</summary>
    [JsonIgnore]
    public SdfBlendOp ComposedBlend => (((Smooth?.Reference is null) && (SmoothRadius == 0f)) ? SdfFieldBlends.ZeroRadiusFormOf(value: (Blend ?? SdfBlendOp.Union)) : (Blend ?? SdfBlendOp.Union));
    /// <summary>Gets each member a shape row may omit and the canonical JSON text of the value its omission means, in
    /// document order. A row omitting <c>id</c> takes its own position in its list. Composition refines a basis row
    /// by naming only the members it changes, so an omitted member is completed once, where a document is read
    /// (<see cref="CreationDocumentJson.Read"/>), after every layer has composed.</summary>
    public static IReadOnlyList<(string Key, string Json)> OmittedMembers { get; } = [
        ("position", "[0, 0, 0]"),
        ("rotation", "[0, 0, 0, 1]"),
        ("scale", "[1, 1, 1]"),
    ];

    /// <summary>Returns the superellipsoid exponent a primitive emits with: the authored exponent, or
    /// <see cref="SdfProgramBuilder.MinSuperellipsoidExponent"/>, the ellipsoid, when none is authored. A shape's
    /// <see cref="Exponent"/> and a palette paint's exponent both resolve here.</summary>
    /// <param name="exponent">The authored exponent, or <see langword="null"/>.</param>
    /// <returns>The exponent.</returns>
    public static float EffectiveExponent(float? exponent) => (exponent ?? SdfProgramBuilder.MinSuperellipsoidExponent);
    /// <summary>Returns the convex polyhedron variant a primitive emits with: the authored variant, or
    /// <see cref="SdfPolyhedron.Tetrahedron"/> when none is authored. A shape's <see cref="Polyhedron"/> and a palette
    /// paint's polyhedron both resolve here.</summary>
    /// <param name="polyhedron">The authored variant, or <see langword="null"/>.</param>
    /// <returns>The polyhedron variant.</returns>
    public static SdfPolyhedron EffectivePolyhedron(SdfPolyhedron? polyhedron) => (polyhedron ?? SdfPolyhedron.Tetrahedron);

    /// <summary>The largest half-extent <see cref="Elongate"/> sweeps a cross-section over, per axis.</summary>
    public const float MaxElongate = 2f;
    /// <summary>The largest bend rate, in radians per unit of local Y, moderated below <see cref="MaxTwist"/>'s
    /// ceiling: the bend operator's Lipschitz factor is worse than twist's (see
    /// <see cref="SdfProgramBuilder.BendY"/>'s remarks).</summary>
    public const float MaxBend = 1.5f;
    /// <summary>The largest dilate (inflation) radius — mirrors <see cref="MaxOnion"/>'s clamp.</summary>
    public const float MaxDilate = 0.2f;
    /// <summary>The most domain operators <see cref="Domain"/> carries.</summary>
    public const int MaxDomainOps = 4;
    /// <summary>The largest onion shell thickness a shape's clamp normalizes to.</summary>
    public const float MaxOnion = 0.2f;
    /// <summary>The largest authored magnitude of <see cref="Shear"/>'s X (linear) or Y (quadratic) component.</summary>
    public const float MaxShear = 4f;
    /// <summary>The largest smooth-blend radius a shape's clamp normalizes to.</summary>
    public const float MaxSmooth = 0.5f;
    /// <summary>The largest twist rate, in radians per unit of local Y (not an isometry, so this stays moderate —
    /// see <see cref="SdfProgramBuilder.TwistY"/>).</summary>
    public const float MaxTwist = 3.0f;
}
/// <summary>One named body part of a creation: the anchor shape whose dynamic pose an entity-part anchor or a look's
/// <c>partDynamics</c> follower reads, and the set of shapes the part covers, which a driver's mask names
/// (<see cref="CreationPartCompiler"/> computes it, and is the one place that does).</summary>
/// <param name="Id">The ordinal, case-sensitive identifier an entity-part anchor or a mask names. Part ids are local to
/// the creation; the engine reserves none.</param>
/// <param name="ShapeId">The stable <see cref="ShapeDocument.Id"/> whose dynamic pose the part publishes.</param>
/// <param name="Shapes">The names of the shapes the part covers, each with every shape that hangs from it through
/// <see cref="ShapeDocument.Parent"/>; null covers the anchor shape and what hangs from it. A subtree rather than a
/// list, so a hand stays a hand when a finger gains a segment.</param>
/// <param name="Except">The ids of parts declared earlier whose shapes this part does not cover, so "the trunk without
/// the arms" is sayable when the root carries the whole body. Parts may overlap: a later part never narrows an earlier
/// one.</param>
public sealed record CreationPartDocument(
    string Id,
    int ShapeId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Shapes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Except = null
);
/// <summary>The form a shape's light takes (<see cref="ShapeDocument.LightsAs"/>).</summary>
[JsonConverter(typeof(Puck.Abstractions.Documents.StrictEnumConverter<ShapeLightForm>))]
public enum ShapeLightForm {
    /// <summary>A box's face (its local +Z, the face its half-extents along X and Y span; a box turned a half turn about
    /// up faces its creation's front) lights what stands before it as a screen's face does.</summary>
    Face,
}
/// <summary>What a solid placement of a creation collides as (<see cref="CreationDocument.Contact"/>). Either way the
/// collider never lies outside the drawn solid (docs/decisions/engine-design.md, "A collider follows the drawn solid").</summary>
[JsonConverter(typeof(Puck.Abstractions.Documents.StrictEnumConverter<CreationContact>))]
public enum CreationContact {
    /// <summary>The solid it draws: its contact shapes under their authored blends and any relief, one field collider per
    /// copy wherever they do not meet as a plain union of primitives.</summary>
    Drawn,
    /// <summary>Its contact shapes' hard union: a smooth union collides as a hard one, so shapes joined only by unions
    /// and smooth unions compile to analytic primitive colliders instead of a field solve. A smooth union only adds to
    /// the drawn solid, so the fillet it draws is left to the drawing and every collider stays inside it. Relief, a
    /// deformation and any other blend still collide as drawn, since they can carry the surface inside the shapes.
    /// For a large organic creation (a tree a body walks up) whose smooth blends are the look, not the footing.</summary>
    Shapes,
}
/// <summary>The creation-level noise-relief facet: bounded hash-lattice fBm displacement
/// (<see cref="SdfOp.NoiseDisplace"/>) applied to the creation's whole composed field inside its stamp
/// scope — irregular rock, terrain, bark. A solid placement collides with the relieved surface: the analytic provider
/// compiles each copy as one field collider over its contact shapes and this relief. Whole-creation motion and scaling
/// carry that composed field on one root; frames, drivers, effectors and followers that move individual parts refuse
/// relief rather than displacing each part independently. The noise samples the creation's
/// local frame, so every stamped copy carries identical relief; a mirrored copy samples the un-mirrored pattern.</summary>
/// <param name="Frequency">The base lattice frequency, cells per creation unit (clamped to
/// (0, <see cref="MaxFrequency"/>]).</param>
/// <param name="Amplitude">The peak displacement in creation units, scaled with the stamp (clamped to (0, <see cref="MaxAmplitude"/>];
/// zero drops the facet).</param>
/// <param name="Octaves">The fBm octave count (null = 4; clamped to 1..<see cref="SdfProgramBuilder.MaxNoiseOctaves"/>).</param>
/// <param name="Gain">The per-octave amplitude factor (null = 0.5; clamped to
/// [<see cref="MinGain"/>, <see cref="MaxGain"/>]).</param>
/// <param name="Lacunarity">The per-octave frequency factor (null = 2; clamped to
/// [<see cref="MinLacunarity"/>, <see cref="MaxLacunarity"/>]).</param>
/// <param name="Seed">The hash seed folded into every lattice corner (null = 0).</param>
/// <param name="Masks">The regions that scale the relief's displacement down (null = none), in authored order: each
/// entry's weight multiplies the relief, so a basin, a pad or a path stands where its shapes put it
/// (<see cref="CreationReliefMaskDocument"/>).</param>
public sealed record CreationNoiseDocument(
    float Frequency,
    float Amplitude,
    int? Octaves = null,
    float? Gain = null,
    float? Lacunarity = null,
    uint? Seed = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CreationReliefMaskDocument>? Masks = null
) {
    /// <summary>The largest authored amplitude, in creation units.</summary>
    public const float MaxAmplitude = 4f;
    /// <summary>The largest authored base frequency, cells per creation unit.</summary>
    public const float MaxFrequency = 8f;
    /// <summary>The largest per-octave gain.</summary>
    public const float MaxGain = 1f;
    /// <summary>The largest per-octave lacunarity.</summary>
    public const float MaxLacunarity = 4f;
    /// <summary>The smallest per-octave gain.</summary>
    public const float MinGain = 0.05f;
    /// <summary>The smallest per-octave lacunarity.</summary>
    public const float MinLacunarity = 1f;
    /// <summary>The share of the relief's amplitude below which an octave is too faint for the bake to resolve.</summary>
    public const float ResolvedOctaveShare = (1f / 16f);

    /// <summary>Returns the spacing a bake resolves this relief at: a quarter of the wavelength of the finest octave that
    /// carries at least <see cref="ResolvedOctaveShare"/> of the amplitude, in creation units. A creation declares
    /// it as its detail (<c>SdfInstanceRange.Detail</c>), so a lattice sized by the creation's extent does not alias the
    /// relief away; fainter octaves fall under the lattice and are drawn only as the field's shading.</summary>
    /// <returns>The spacing, in creation units; zero for a facet with no positive frequency.</returns>
    public float DetailSpacing() => DetailSpacing(
        frequency: MathF.Abs(x: Frequency),
        octaves: Math.Clamp(value: (Octaves ?? 4), min: 1, max: SdfProgramBuilder.MaxNoiseOctaves),
        gain: Math.Clamp(value: (Gain ?? 0.5f), min: MinGain, max: MaxGain),
        lacunarity: Math.Clamp(value: (Lacunarity ?? 2f), min: MinLacunarity, max: MaxLacunarity)
    );

    internal static float DetailSpacing(float frequency, int octaves, float gain, float lacunarity) {
        var total = 0f;
        var power = 1f;

        for (var octave = 0; (octave < octaves); octave++) {
            total += power;
            power *= gain;
        }

        var share = 1f;

        // The first octave carries the largest share, so the walk always keeps it.
        for (var octave = 1; (octave < octaves); octave++) {
            share *= gain;
            if ((share / total) < ResolvedOctaveShare) { break; }
            frequency *= lacunarity;
        }

        return ((frequency > 0f) ? (0.25f / frequency) : 0f);
    }
    /// <summary>Returns the derived march step factor of this facet's resolved parameters, its masks' band slopes
    /// included (<see cref="SdfReliefMask.BandSlope"/>), in creation units: the bound the program charges the
    /// relief at, through its point factor. A mask whose band describes none adds nothing; validation refuses it.</summary>
    /// <returns>The multiplicative step factor (1 = inert).</returns>
    public float StepFactor() => SdfProgram.NoiseDisplaceStepFactor(
        amplitude: MathF.Abs(x: Amplitude),
        frequency: MathF.Abs(x: Frequency),
        gain: (Gain ?? 0.5f),
        lacunarity: (Lacunarity ?? 2f),
        maskSlope: (Masks ?? []).Sum(selector: static mask => ((SdfReliefBand.TryOf(band: out var band, inside: (mask.Inside ?? 0f), outside: (mask.Outside ?? 1f), start: (mask.Start ?? 0f), width: mask.Fade) is null)
            ? SdfReliefMask.BandSlope(band: band)
            : 0f)),
        octaves: (Octaves ?? 4)
    );
}
/// <summary>One region of a creation's relief mask (<see cref="CreationNoiseDocument.Masks"/>): shapes in the creation's
/// frame, joined by hard union, whose distance <c>m</c> sets a weight
/// <c>inside + (outside − inside)·smoothstep(start, start + fade, m)</c> on the relief's displacement. The shapes only
/// measure distance to the region: they add no surface, take no material and never join the composed solid, and the
/// same field reaches drawing and contact (<see cref="CreationStampEmitter.EmitNoise(SdfProgramBuilder, CreationNoiseDocument, CreationStampTransform)"/>).
/// With <paramref name="Inside"/> zero the relief is exactly zero on and inside the region, so a carve or pad that is its
/// own region keeps its authored surface; a band at least <c>9/8 · amplitude · |outside − inside|</c> wide opens no
/// hidden pocket under a thin carved floor.</summary>
/// <param name="Shapes">The region's shapes, at least one: geometry only (type, name, pose, scale, exponent, rounding), each
/// a box, a sphere, an ellipsoid, a superellipsoid, a capsule scaled alike in X and Z or a plane
/// (<see cref="SdfReliefRegion.Lower"/>). A relief's masks hold at most <see cref="SdfReliefMask.MaxRegions"/> shapes in
/// all.</param>
/// <param name="Fade">The band's width, in creation units, at least 2⁻¹²; snapped to a multiple of 2⁻¹²
/// (<see cref="SdfReliefBand"/>).</param>
/// <param name="Start">Where the band starts, as a distance in creation units from the region's surface; negative starts
/// it inside the region (null = 0). Snapped to a multiple of 2⁻¹²; the start, the fade and their sum lie within
/// <see cref="SdfReliefBand.Limit"/> units.</param>
/// <param name="Inside">The weight on and inside the region, in [0, 1] (null = 0), snapped to a multiple of 2⁻¹⁶.</param>
/// <param name="Outside">The weight past the band, in [0, 1] (null = 1), snapped to a multiple of 2⁻¹⁶.</param>
public sealed record CreationReliefMaskDocument(
    IReadOnlyList<ShapeDocument> Shapes,
    float Fade,
    float? Start = null,
    float? Inside = null,
    float? Outside = null
);
/// <summary>
/// One engraved/embossed text run a creation carries — a string laid onto one of the creation's own surfaces (a shop
/// facade, a marquee band), stored as text-plus-placement and expanded at world-emission time into
/// <see cref="SdfShapeType.Glyph"/> shapes via the shared font atlas + <c>Puck.Text.TextLayout</c> (never persisted
/// pre-expanded, so the run stays font-independent on the wire). The run sits on its own plane (<paramref name="Position"/>
/// centre + <paramref name="Rotation"/>, in the creation's workbench space: local +X = advance, +Y = ascent, +Z = the
/// relief normal). The glyph slab straddles the host surface, so the lettering is proud (emboss / Union) or recessed
/// (engrave / Subtraction) but never coplanar — coincident zero-sets speckle (docs/rendering/sdf/text-and-glyphs.md).
/// <paramref name="Position"/>/<paramref name="Rotation"/> are in the creation's frame, so an unturned run reads from
/// +Z, behind a creation facing −Z: a run on its front turns a half turn about up.
/// </summary>
/// <param name="Text">The run's text (whitespace / unmapped code points advance the pen without a glyph).</param>
/// <param name="Position">The run's anchor centre on the host surface (workbench space).</param>
/// <param name="Rotation">The run plane's orientation (local +X advance, +Y ascent, +Z the relief normal).</param>
/// <param name="EmHeight">The world height of one em, in the creation's own (pre-placement) units.</param>
/// <param name="Depth">The glyph extrude half-depth — the relief the slab straddles the surface by (null =
/// <see cref="DefaultDepth"/>).</param>
/// <param name="Mode"><c>engrave</c> (Subtraction — a carved recess) or <c>emboss</c> (Union — proud relief); null = emboss.</param>
/// <param name="Material">The palette slot the letters shade with (null = 0).</param>
/// <param name="Font">The world text catalog font name; null selects that catalog's default font.</param>
/// <param name="MaxWidth">The greedy word wrap width, in the creation's own units (null = only explicit line
/// feeds break lines). Must be positive when present.</param>
/// <param name="Align"><c>left</c>, <c>center</c>, or <c>right</c> — how lines position against the block's widest
/// line (null = left).</param>
/// <param name="Tracking">Extra advance after every glyph, in em units (null = 0; negative tightens).</param>
/// <param name="LineSpacing">A multiplier on the font's line height for the baseline step between lines (null = 1).</param>
/// <param name="ShapeId">The shape the run rides, or null for a run placed in creation space. A riding run's
/// <paramref name="Position"/>/<paramref name="Rotation"/> are in that shape's unit-local frame: scaled by the shape's
/// scale, then rotated and translated with it, so the run stays on the surface as the shape resizes.</param>
/// <param name="Anchor">Which line of the block <paramref name="Position"/> marks, one of <see cref="AnchorNames"/>:
/// <c>baseline</c> (the first line's baseline, the default), <c>capTop</c>, <c>capMiddle</c> (the middle of the
/// capitals, first line's cap top to last line's baseline), <c>top</c>, <c>middle</c> or <c>bottom</c> (the text box's
/// ascent and descent), from the font's own metrics.</param>
public sealed record TextRunDocument(
    string Text,
    DocumentVector3 Position,
    DocumentQuaternion Rotation,
    float EmHeight,
    float? Depth,
    string? Mode,
    int? Material,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Font = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    float? MaxWidth = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Align = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    float? Tracking = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    float? LineSpacing = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? ShapeId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Anchor = null
) {
    /// <summary>The anchor names, each the typographic line of the block <see cref="Position"/> marks
    /// (<see cref="Puck.Text.TextVerticalAnchor"/>), in the order of that enum.</summary>
    public static IReadOnlyList<string> AnchorNames { get; } = ["baseline", "capTop", "capMiddle", "top", "middle", "bottom"];
    /// <summary>The center alignment name.</summary>
    public const string AlignCenter = "center";
    /// <summary>The left alignment name (the default).</summary>
    public const string AlignLeft = "left";
    /// <summary>The right alignment name.</summary>
    public const string AlignRight = "right";
    /// <summary>The largest line-spacing multiplier a run's clamp normalizes to.</summary>
    public const float MaxLineSpacing = 4f;
    /// <summary>The widest tracking magnitude a run's clamp normalizes to, in em units.</summary>
    public const float MaxTracking = 2f;
    /// <summary>The line-spacing multiplier clamp bounds.</summary>
    public const float MinLineSpacing = 0.25f;
    /// <summary>The emboss mode name (Union — proud relief; the default).</summary>
    public const string ModeEmboss = "emboss";
    /// <summary>The engrave mode name (Subtraction — a carved recess).</summary>
    public const string ModeEngrave = "engrave";
    /// <summary>The relief a run without a <see cref="Depth"/> takes, in the creation's own units.</summary>
    public const float DefaultDepth = 0.02f;

    /// <summary>Returns the alignment an authored name selects: <see cref="AlignCenter"/>, <see cref="AlignRight"/>
    /// or <see cref="AlignLeft"/>.</summary>
    /// <param name="align">The authored name, or <see langword="null"/>.</param>
    /// <param name="fallback">The alignment of a null or unrecognized name.</param>
    /// <returns>The alignment.</returns>
    public static Puck.Text.TextAlignment AlignmentOf(string? align, Puck.Text.TextAlignment fallback = Puck.Text.TextAlignment.Left) => align switch {
        AlignCenter => Puck.Text.TextAlignment.Center,
        AlignRight => Puck.Text.TextAlignment.Right,
        AlignLeft => Puck.Text.TextAlignment.Left,
        _ => fallback,
    };
    /// <summary>Returns the vertical anchor an authored name selects, or <see langword="null"/> for a name that is not
    /// one of <see cref="AnchorNames"/>; an absent name is the baseline.</summary>
    /// <param name="anchor">The authored name, or <see langword="null"/>.</param>
    /// <returns>The anchor, or <see langword="null"/>.</returns>
    public static Puck.Text.TextVerticalAnchor? AnchorOf(string? anchor) {
        if (anchor is null) { return Puck.Text.TextVerticalAnchor.Baseline; }
        for (var index = 0; (index < AnchorNames.Count); index++) {
            if (string.Equals(a: AnchorNames[index], b: anchor, comparisonType: StringComparison.Ordinal)) { return (Puck.Text.TextVerticalAnchor)index; }
        }

        return null;
    }
    /// <summary>Gets the run's relief, the half depth its glyph slab straddles its surface by, in the creation's own
    /// units.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public float Relief => (Depth ?? DefaultDepth);
    /// <summary>Gets whether the run carves its letters into the surface (<see cref="ModeEngrave"/>) rather than raising
    /// them from it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Engraves => string.Equals(a: Mode, b: ModeEngrave, comparisonType: StringComparison.Ordinal);
    /// <summary>The number of glyph shapes this run expands to in <see cref="CreationDocument.StampShapeCount"/>'s bake-work
    /// report — its non-whitespace
    /// Unicode scalar count, a conservative upper bound of the atlas's laid-out placements (which skip whitespace and
    /// unmapped code points). Counted in runes, matching the one-glyph-per-scalar expansion, so a supplementary-plane
    /// scalar (a surrogate pair) counts once, not twice. Whitespace-only / empty text contributes nothing.
    /// Derived (recomputed from <see cref="Text"/>), so it is kept off the wire.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int GlyphCount {
        get {
            if (Text is not { Length: > 0 } text) {
                return 0;
            }

            var count = 0;

            foreach (var rune in text.EnumerateRunes()) {
                if (!System.Text.Rune.IsWhiteSpace(value: rune)) {
                    count++;
                }
            }

            return count;
        }
    }
}
/// <summary>One IK chain on the wire. Carries no rest geometry (joint pivots, bone lengths) of its own — a chain
/// consumer derives that from the member shapes' current positions; only the goal/pole live pose and the member list
/// persist here.</summary>
/// <param name="Id">The chain's stable id.</param>
/// <param name="Name">The player-given name (null = unnamed).</param>
/// <param name="Shapes">The member shape ids, root→tip order.</param>
/// <param name="Kind"><see cref="KindLimb"/> or <see cref="KindSpine"/> (null = limb when exactly 3 shapes, else spine).</param>
/// <param name="Goal">The live goal position (null = the rest tip — re-seeded at load).</param>
/// <param name="Pole">The bend-direction hint (null = above the root — re-seeded at load).</param>
public sealed record ChainDocument(
    int Id,
    string? Name,
    IReadOnlyList<int> Shapes,
    string? Kind,
    DocumentVector3? Goal,
    DocumentVector3? Pole
) {
    /// <summary>The "limb" kind name (exactly 3 shapes / 2 bones, two-bone IK).</summary>
    public const string KindLimb = "limb";
    /// <summary>The "spine" kind name (any length ≥ 2, single-pass drag solve).</summary>
    public const string KindSpine = "spine";
}
/// <summary>One timeline frame on the wire: a named full snapshot of every shape's transform. Part of the
/// hold-style animation timeline — authored frames replayed with no interpolation.</summary>
/// <param name="Name">The frame's name (<c>rest</c> is the live pose).</param>
/// <param name="Transforms">The per-shape transform snapshots, keyed by shape id.</param>
public sealed record FrameDocument(string Name, IReadOnlyList<FrameTransformDocument> Transforms);
/// <summary>One shape's rigid pose inside a timeline frame. A frame carries no scale: a frame pose rides the shape's
/// dynamic slot, which holds a position and an orientation, while a shape's scale is baked into its geometry.</summary>
/// <param name="Id">The shape id the snapshot belongs to.</param>
/// <param name="Position">The pose position.</param>
/// <param name="Rotation">The pose orientation.</param>
public sealed record FrameTransformDocument(int Id, DocumentVector3 Position, DocumentQuaternion Rotation);
/// <summary>
/// One camera eye a creation carries — a posed viewpoint anchored to one of the creation's own shapes (a
/// <see cref="ShapeDocument.Id"/>), so the eye rides that shape's live pose through IK/animation frames. This is the
/// creation-side twin of a world document's placed camera: the lantern-fish's lens dangling off its lure becomes one
/// entry here rather than a hardcoded engine. The offset pose (position/yaw/pitch) is relative to the anchored
/// shape's frame; the feed it produces is wired onto a screen by name through the creation's behavior manifest (see
/// <see cref="CreationBehaviorDocument"/>) or a world's wiring table.
/// </summary>
/// <param name="Id">The eye's stable id within the creation.</param>
/// <param name="ShapeId">The anchored shape id (a <see cref="ShapeDocument.Id"/>). A camera naming a missing shape is
/// dropped at load (its offset frame has no anchor).</param>
/// <param name="Position">The eye offset from the anchored shape's frame origin, in the creation's frame.</param>
/// <param name="Yaw">The eye heading offset, degrees (null = 0).</param>
/// <param name="Pitch">The eye tilt offset, degrees (null = 0).</param>
/// <param name="Fov">The vertical field of view, degrees (null = the engine default).</param>
/// <param name="Focus">The look-at target distance ahead (null = 1).</param>
/// <param name="Feed">The named feed this eye publishes (null = the eye's id as a name). A screen face wired to this
/// name shows this eye's live render — pure data, no creature-specific channel.</param>
public sealed record CreationCameraDocument(
    int Id,
    int ShapeId,
    DocumentVector3 Position,
    float? Yaw,
    float? Pitch,
    float? Fov,
    float? Focus,
    string? Feed
);
/// <summary>One screen face a creation declares — a surface on the creation (backed by one of its shapes) that shows a
/// feed: by default the source it names (a host feed such as <c>emotes</c>), and wirable to
/// any camera feed (a creation camera's named feed, another creation's feed, a world camera) purely by naming a
/// different default source. No feature-specific channel exists — a face is just a screen surface with a default wire,
/// and the wiring model does the rest.</summary>
/// <param name="Name">The face's name (a wiring handle — <c>face</c> by default).</param>
/// <param name="ShapeId">The shape whose surface is the screen (a <see cref="ShapeDocument.Id"/>; -1/null = the whole
/// creation's canonical face surface, resolved by the consumer).</param>
/// <param name="DefaultSource">The feed this face shows when nothing else is wired, as a source token a consuming world
/// resolves through a closed four-token map — <c>none</c> (unbound glass), <c>test</c> (the test pattern), and
/// <c>camera:&lt;name&gt;</c> / <c>feed:&lt;name&gt;</c> (a View of the named camera, resolved against the placement's
/// derived creation-eye feeds then the world's own camera rows). An unrecognized token (including a bare
/// <c>named:emotes</c>, which named a host registry no world provides) shows unbound glass. Null = unbound glass
/// until a world's face override wires a feed.</param>
public sealed record CreationFaceDocument(
    string Name,
    int? ShapeId,
    string? DefaultSource
);
/// <summary>One sound a creation carries — a creature/phenomenon voice as data, following <see cref="CreationFaceDocument"/>'s
/// named-wiring shape: a name (the wiring handle), an optional anchoring shape the voice emits from (null = the
/// creation's root), and the <c>puck.synthesizer-patch.v1</c> patch inline — creations stay portable, and the existing creation
/// hash covers the voice with no new pin machinery. A world placement of a sound-bearing creation auto-surfaces an
/// audio emitter anchored to the placement (root or the named shape); the placement row's own emission facet remains
/// the per-instance override channel.</summary>
/// <param name="Name">The sound's name (a wiring handle — <c>sound</c> by default; unique within the creation).</param>
/// <param name="ShapeId">The shape the voice emits from (a <see cref="ShapeDocument.Id"/>; null = the creation's
/// root). A sound naming a missing shape is dropped at load (the post-edit-deletion self-heal, mirroring faces).</param>
/// <param name="Patch">The voice's <c>puck.synthesizer-patch.v1</c> patch, inline (validated through the synth family's own
/// canonicalizer as part of creation validation).</param>
/// <param name="Level">The emitter level (null = 1 — unity).</param>
/// <param name="Radius">The audible support radius in world units (null = the consuming world's default speaker
/// radius).</param>
public sealed record CreationSoundDocument(
    string Name,
    int? ShapeId,
    SynthPatchDocument Patch,
    float? Level,
    float? Radius
) {
    /// <summary>The largest level/gain any audio-shaped document field admits — headroom above unity while every
    /// Q16 composite gain the mix path multiplies stays far inside int range. World-side gain bounds reference this
    /// same ceiling so the vocabulary cannot fork.</summary>
    public const float MaxLevel = 8f;
}
/// <summary>
/// A creation's behavior manifest — the behavioral facts a creation carries so consumers stop re-supplying them by
/// hand. A loaded fish without one walks because nothing records that it swims; this makes those facts data. Minimal
/// and normalized: a locomotion mode, the creation's declared faces (screen surfaces that show named feeds), and its
/// declared sounds (synth voices that emit from its body).
/// </summary>
/// <param name="Locomotion">How the creation moves, as a free-text token a consuming world resolves as a kit name: a
/// creation declaring <c>swim</c> inhabits the world's kit row named <c>swim</c> when a placement's inhabit facet omits
/// an explicit kit (a world declaring no such kit rejects the placement loudly, naming every kit it declares). It is not
/// a closed enum — the runtime answer to "how does it move" is the resolved <c>WorldKit.Model</c>, never this string
/// parsed per frame. Null = walk.</param>
/// <param name="Faces">The declared screen faces (null = none). A creation with a face shows a feed on its body; the
/// face's default source is pure data, wirable to any camera feed.</param>
/// <param name="Sounds">The declared sounds (null = none). Omitted from the wire when null, so a creation authored
/// without this member serializes to unchanged bytes.</param>
/// <param name="ReducedRateAtDistance">Whether a placed copy of the creation may animate at the update-rate lever's
/// reduced tiers (<c>world.rates bodies</c>: at least 30 or 15 updates a second) while it stands small on every view
/// that may see it. Null or false = full rate wherever anything may show or read it; a copy nothing may show holds
/// either way. A body-rooted creation takes the reduced tiers whatever this says.</param>
/// <param name="RestRate">The most often a body wearing the creation re-poses while it rests, in updates a second: while
/// its root and every input its rig reads stand as they stood at its last pose, its idle motion (a breath, a sway) updates
/// at most this often. Null = as often as the motion its parts were measured to make needs (the update-rate lever's tiers,
/// <c>world.rates bodies</c>). A stride or any other input that starts the body moving poses it on that frame whatever
/// this says. Positive; a value of 60 or more is every frame.</param>
/// <param name="FlowBend">The presentation bend of a mesh template copy, or null for a rigid copy.</param>
public sealed record CreationBehaviorDocument(
    string? Locomotion,
    IReadOnlyList<CreationFaceDocument>? Faces,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<CreationSoundDocument>? Sounds = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? ReducedRateAtDistance = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    float? RestRate = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    CreationFlowBendDocument? FlowBend = null
);

/// <summary>Bends a mesh template copy above its root along a world-space palette flow.</summary>
/// <param name="Slot">The creation palette slot supplying the shared flow.</param>
/// <param name="Height">The positive local height above the root at which the bend reaches full weight.</param>
/// <param name="Distance">The maximum lateral offset in creation units. Zero keeps the copy rigid.</param>
public sealed record CreationFlowBendDocument(int Slot, float Height, float Distance);
/// <summary>
/// The <c>puck.creation.v2</c> document — an authored scene as data, the everything-as-data payoff for authoring: a
/// creation can be named, saved, reloaded, and handed to a bake/forge headlessly. Document doctrine applies
/// throughout: every optional member is declared nullable (the polymorphic parse path skips property initializers —
/// an omitted member arrives null regardless), validated only when present, and normalized at consumption (see
/// <see cref="CreationCanonicalizer"/>). Every <see cref="System.Numerics.Vector2"/>/<see cref="System.Numerics.Vector3"/>
/// in this document graph is an <c>[x, y]</c>/<c>[x, y, z]</c> array on the wire, and every
/// <see cref="System.Numerics.Quaternion"/> is <c>[x, y, z, w]</c> — the object form is refused (see
/// <see cref="Puck.Assets.Documents.QuaternionJsonConverter"/>).
/// </summary>
/// <param name="Schema">The document version tag (<c>puck.creation.v2</c>).</param>
/// <param name="Name">The creation's handle, authored literally or through a containing world's Text state cell;
/// normalization narrows a literal value to letters, digits, dashes, and underscores.</param>
/// <param name="Palette">The material palette (null = the default sweep).</param>
/// <param name="Shapes">The authored shapes (null = empty).</param>
/// <param name="Frames">The animation timeline frames (null = none).</param>
/// <param name="Chains">The IK rig's chains (null = none). Shapes stay flat; a chain only references shape ids.</param>
/// <param name="Cameras">The creation's anchored camera eyes (null = none). Each rides a shape and produces a named
/// feed — the lantern-fish's lure lens is one entry here.</param>
/// <param name="Behavior">The behavior manifest (null = the defaults: walks, no face). Records how the creation moves
/// and any screen faces it declares, so consumers stop re-supplying those facts by hand.</param>
/// <param name="TextRuns">The engraved/embossed text runs the creation carries (null/empty = none). Each is a string
/// laid onto a surface, expanded at emission into <see cref="SdfShapeType.Glyph"/> shapes — see
/// <see cref="TextRunDocument"/>. Omitted from the wire when null, so a creation authored without this member
/// serializes to unchanged bytes.</param>
/// <param name="Parts">The authored part identities this creation publishes when used as an entity look (null = none).
/// Each maps a stable identifier to one shape's dynamic transform.</param>
/// <param name="Noise">The creation-level noise-relief facet (null = none) — see
/// <see cref="CreationNoiseDocument"/>. Omitted from the wire when null, so a creation authored without it
/// serializes to unchanged bytes.</param>
/// <param name="Drivers">The named animation drivers (null = none), any number — see
/// <see cref="CreationDriverDocument"/>. A shape's <see cref="ShapeDocument.Swings"/>/<see cref="ShapeDocument.Slides"/>
/// name one of these. Presentation-only, like the facets that read them.</param>
/// <param name="Effectors">The inverse-kinematics effectors (null = none), any number — see
/// <see cref="CreationEffectorDocument"/>. Each corrects a chain of this creation's own shapes so its tip reaches a
/// target, composing after the drivers and the parent chain. Presentation-only, like the drivers.</param>
/// <param name="Volumes">The bounded participating volumes (null = none), any number — see <see cref="VolumeDocument"/>.
/// Every placement's and body's are candidates for one frame's volume table, which holds the
/// <see cref="Puck.SignedDistance.SdfProgramBuilder.MaxVolumes"/> live ones the views see nearest. Each rides the
/// creation root's or a named shape's dynamic slot; a static placement bakes its frame in. Presentation-only: no
/// distance field, no collider.</param>
/// <param name="SizeBy">Optional numeric state binding (state.row[.key]) whose authority value, clamped to [0, 1],
/// uniformly scales the creation about its origin. Zero hides it and removes contact. A solid draws the exact size
/// contact sampled before body motion, published with that tick's snapshot; presentation easing never drives contact.</param>
/// <param name="Clips">The pose clips (null = none), each key poses on joints played by one of <see cref="Drivers"/> —
/// see <see cref="CreationClipDocument"/>. Presentation-only, like the drivers.</param>
/// <param name="Contact">What a solid placement of this creation collides as (null = <see cref="CreationContact.Drawn"/>);
/// see <see cref="CreationContact"/>.</param>
/// <param name="SizeAbout">The point, in the creation's own units, <paramref name="SizeBy"/> scales about (null = the
/// origin): a creation sized by state keeps this point where it stands, so an exhibit resting on a stand can grow and
/// shrink about its own centre. A literal point; drawn and contact alike.</param>
/// <param name="PaletteAttach">What this creation does to the palette slots of the creation it attaches to (null =
/// nothing): each entry defines a slot its base leaves open or adds paints to one (see
/// <see cref="PaletteAttachDocument"/>). Only an attachment carries it (<see cref="CreationAttachments"/>); an
/// attachment carries no palette of its own, since its shapes name its base's slots.</param>
/// <param name="Colors">The creation's named colours (null = none), each a name and a colour (see
/// <see cref="CreationColorDocument"/>). A palette colour, fill, bleed, glass scatter, surface, radial stop, paint colour or
/// paint tone written <c>@&lt;name&gt;</c> takes the named colour when the creation is normalized
/// (<see cref="CreationColors"/>). An attachment's colours replace its base's colours of the same names, so an
/// attachment that carries only colours recolours every surface and paint naming them.</param>
/// <param name="FinestDetail">The finest spacing, in metres at the creation's drawn size, its bake contours a small
/// feature at (null = <see cref="DefaultFinestDetail"/>): a rounding, a thin plate or a small round shape asks for a
/// spacing its size implies, and bakes no finer than this. A palm-sized creation seen at palm scale authors a finer one
/// so its rivets and stalks contour round; a view too far to resolve the spacing never bakes it. Between
/// <see cref="MinFinestDetail"/> and <see cref="MaxFinestDetail"/>.</param>
public sealed record CreationDocument(
    string? Schema,
    DocumentIdentifier? Name,
    IReadOnlyList<PaletteEntryDocument>? Palette,
    IReadOnlyList<ShapeDocument>? Shapes,
    IReadOnlyList<FrameDocument>? Frames,
    IReadOnlyList<ChainDocument>? Chains = null,
    IReadOnlyList<CreationCameraDocument>? Cameras = null,
    CreationBehaviorDocument? Behavior = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<TextRunDocument>? TextRuns = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<CreationPartDocument>? Parts = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    CreationNoiseDocument? Noise = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<CreationDriverDocument>? Drivers = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<CreationEffectorDocument>? Effectors = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<VolumeDocument>? Volumes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SizeBy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CreationClipDocument>? Clips = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CreationContact? Contact = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentVector3? SizeAbout = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<PaletteAttachDocument>? PaletteAttach = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CreationColorDocument>? Colors = null,
    [property: DocumentUnit("m")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? FinestDetail = null
) {
    /// <summary>The finest spacing a creation's bake contours it at when it authors none, in metres: a body a camera
    /// comes within arm's reach of resolves its curves at it.</summary>
    public const float DefaultFinestDetail = 0.002f;
    /// <summary>The least <see cref="FinestDetail"/> a creation may author, in metres: the mesh ladder's finest cell.</summary>
    public const float MinFinestDetail = 0.001f;
    /// <summary>The greatest <see cref="FinestDetail"/> a creation may author, in metres.</summary>
    public const float MaxFinestDetail = 0.05f;

    /// <summary>Returns the finest spacing the creation's bake contours it at, in metres at its drawn size:
    /// <see cref="FinestDetail"/>, or <see cref="DefaultFinestDetail"/> when it authors none.</summary>
    /// <returns>The spacing, within <see cref="MinFinestDetail"/> and <see cref="MaxFinestDetail"/>.</returns>
    public float FinestSpacing() => Math.Clamp(value: (FinestDetail ?? DefaultFinestDetail), min: MinFinestDetail, max: MaxFinestDetail);

    /// <summary>Returns the creation-space point <see cref="SizeBy"/> scales about: <see cref="SizeAbout"/>'s literal
    /// point, or the origin when it names none.</summary>
    /// <returns>The point, in the creation's own units.</returns>
    public System.Numerics.Vector3 SizePivot() => ((SizeAbout is { Reference: null } about) ? about.Value : System.Numerics.Vector3.Zero);
    /// <summary>The version tag every saved document carries.</summary>
    public const string CurrentSchema = "puck.creation.v2";
    /// <summary>The version tag of a creation written in the retired author frame; validation refuses it by name, saying
    /// how to write it in the engine's frame.</summary>
    public const string RetiredSchema = "puck.creation.v1";
    /// <summary>The material palette's slot count — <see cref="ShapeDocument.Material"/>/<see cref="TextRunDocument.Material"/>
    /// clamp into <c>[0, PaletteSize)</c> at normalization.</summary>
    public const int PaletteSize = 32;
    /// <summary>The most paints one palette slot draws (<see cref="PaletteEntryDocument.Paints"/>).</summary>
    public const int MaxPalettePaints = SdfAppearance.MaxPaintsPerMaterial;

    /// <summary>Unknown sections preserved across a round-trip — the data-side plugin extensibility posture. Null
    /// when the document carries no unknown members. A settable (not <c>init</c>)
    /// accessor is required: System.Text.Json appends to it during deserialization.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public IDictionary<string, JsonElement>? Extensions { get; set; }

    /// <summary>Gets, for a composed creation (<see cref="CreationAttachments.Compose"/>), the index in
    /// <see cref="Shapes"/> where each attachment's shapes begin, in order; <see langword="null"/> for any other
    /// creation. An attachment's shape that hangs from nothing of its own attachment owns a slot
    /// (<see cref="CreationRigWriters.Attached"/>). Only the composer sets it, and it never crosses the wire.</summary>
    [JsonIgnore]
    public IReadOnlyList<int>? AttachmentStarts { get; internal init; }

    /// <summary>Gets whether this is a rig's lowered document (<see cref="CreationRig.Document"/>): its shapes' swings
    /// and slides and its clips are removed because the rig plays them, so <see cref="CreationRig.Compile"/> refuses it. Only a rig
    /// sets it, and it never crosses the wire.</summary>
    [JsonIgnore]
    public bool Lowered { get; internal init; }

    /// <summary>Returns whether a shape's palette slot is glass (<see cref="PaletteEntryDocument.Glass"/>): the shape
    /// bakes and draws apart from the creation's opaque shapes. A shape naming no slot, or one past the palette, reads
    /// the slot the stampers resolve it to, the nearest within the palette.</summary>
    /// <param name="shape">The shape.</param>
    /// <returns><see langword="true"/> for a glass shape.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="shape"/> is <see langword="null"/>.</exception>
    public bool IsGlassShape(ShapeDocument shape) {
        ArgumentNullException.ThrowIfNull(argument: shape);

        var palette = (Palette ?? []);
        var count = Math.Min(val1: palette.Count, val2: PaletteSize);

        if (count == 0) { return false; }

        return palette[Math.Clamp(value: (shape.Material ?? 0), max: (count - 1), min: 0)].IsGlass;
    }

    /// <summary>Gets whether any shape of the creation is glass (<see cref="IsGlassShape"/>).</summary>
    [JsonIgnore]
    public bool HasGlass => (Shapes ?? []).Any(predicate: IsGlassShape);

    /// <summary>Returns whether any glass shape of the creation composes by something other than a plain union with
    /// the glass shapes before it, so the glass shapes need a field scope of their own when they emit apart from the
    /// opaque ones.</summary>
    /// <returns><see langword="true"/> when a glass shape blends other than by union.</returns>
    public bool GlassNeedsScope() {
        foreach (var shape in (Shapes ?? [])) {
            if (IsGlassShape(shape: shape) && (SdfFieldBlends.SmoothFamilyOf(value: shape.ComposedBlend) is not (SdfBlendOp.Union or SdfBlendOp.SmoothUnion))) {
                return true;
            }
        }

        return false;
    }
    /// <summary>The creation's bake work in shape operands, a report and never an admission budget (nothing refuses a
    /// creation for this count): its authored shapes (a panelled shape counts as 2 — its
    /// eroded copy is a second emitted primitive; each of a shape's trims counts 2 more — the host's own eroded copy
    /// plus the reference's own dilated copy) plus every text run's expanded glyph count (a run counts as its
    /// letters — a world stamps text as real Glyph geometry).</summary>
    /// <returns>The total shape count a placement of this creation emits.</returns>
    public int StampShapeCount() {
        var count = 0;

        foreach (var shape in (Shapes ?? [])) {
            count += ((shape.Panel is not null)
                ? 2
                : 1
            );
            count += (2 * (shape.Trims?.Count ?? 0));
        }

        foreach (var run in (TextRuns ?? [])) {
            count += run.GlyphCount;
        }

        return count;
    }
}
