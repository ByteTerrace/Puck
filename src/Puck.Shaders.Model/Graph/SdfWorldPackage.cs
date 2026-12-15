using Puck.Abstractions.Gpu;
using Puck.Hosting;

namespace Puck.Shaders;

/// <summary>
/// The <see cref="RenderGraphPackageCatalog.SdfWorld"/> package's declaration: the values and resources every one of its
/// kernels reads from its pass group, the layout facts its storages are sized by, and the fragment it runs as.
/// <para>Every compute pass of the fragment reads one interface, <see cref="Members"/>, whose pass block holds the extent
/// and the world values in ordinal name order and whose resources follow; the bake's mask and sampler, which run as the
/// residency's background GPU work rather than in the fragment, read their own (<see cref="BakeMembers"/>), which holds
/// only what the bake reads. A buffer one pass writes and a later pass reads is two members over the one buffer: a
/// read-write member named with an <c>RW</c> suffix for its writer, and a read-only member for its readers.</para>
/// <para>The fragment (<see cref="NativeFragment"/>) is one view of the residency's baked meshes: the view's mesh
/// rasterization, the surface pass that writes every pixel's visibility record from it and the residency's shared shadow
/// layers (<c>SdfWorldShadows</c>, which no view's graph draws), shading the records into the lit image, then the sky's
/// field runs and the composite that writes the output. Its scratch is retained, one allocation shared by every frame
/// slot, and scales with the counts its host resolves: the view's extent, one viewport, and the program's instance-mask
/// words.</para>
/// </summary>
public static partial class SdfWorldPackage {
    /// <summary>The pass-group value holding the render extent in pixels: the per-view visibility record stride.</summary>
    public const string ImageExtent = "imageExtent";
    /// <summary>The pass-group value holding every view the dispatch set renders.</summary>
    public const string ViewportCount = "viewportCount";
    /// <summary>The pass-group value holding one past the highest screen whose source is bound this frame, or zero when
    /// none is: the bound the screen-light loop runs to.</summary>
    public const string ScreenCount = "screenCount";
    /// <summary>The pass-group value holding the live program's instance-mask width: the words one bake lattice's mask
    /// holds before its summary.</summary>
    public const string InstanceMaskWordCount = "instanceMaskWordCount";
    /// <summary>The pass-group value naming the view the dispatch set renders, whose visibility records it indexes.</summary>
    public const string ViewBase = "viewBase";
    /// <summary>The pass-group value holding the frame's mesh draws, or zero when no mesh draws: the surface pass reads the
    /// mesh visibility target only when it is non-zero.</summary>
    public const string MeshDraws = "meshDraws";
    /// <summary>The pass-group value holding the look entries the bound entry region holds this frame: the bound every
    /// look-entry word read holds its entry to (<c>sdfMeshEntryWord</c>), so no read asks the buffer its size.</summary>
    public const string MeshEntryCount = "meshEntries";
    /// <summary>The pass-group value holding the view's camera position in world space (<c>float3</c>).</summary>
    public const string ViewPosition = "viewPosition";
    /// <summary>The pass-group value holding the position a pass thins thinned draws from (<c>float4</c>, <c>sdfMeshThinScale</c>):
    /// a camera view's position with <c>w</c> one, so every pass that draws or reconstructs what the view shows thins it
    /// alike; zero for a pass that reads the world whole (a shadow cascade).</summary>
    public const string ThinViewer = "thinViewer";
    /// <summary>The pass-group value holding the view's unit right axis in world space (<c>float3</c>).</summary>
    public const string ViewRight = "viewRight";
    /// <summary>The pass-group value holding the view's unit up axis in world space (<c>float3</c>).</summary>
    public const string ViewUp = "viewUp";
    /// <summary>The pass-group value holding the view's unit forward axis in world space (<c>float3</c>).</summary>
    public const string ViewForward = "viewForward";
    /// <summary>The pass-group value holding the tangent of half the view's vertical field of view (<c>float</c>).</summary>
    public const string TanHalfFieldOfView = "tanHalfFieldOfView";
    /// <summary>The pass-group value holding the view's width over its height (<c>float</c>).</summary>
    public const string AspectRatio = "aspectRatio";
    /// <summary>The pass-group value holding the off-axis frustum's tangent-space center offset, zero for a symmetric
    /// camera (<c>float2</c>).</summary>
    public const string FrustumOffset = "frustumOffset";
    /// <summary>The ray offset in render pixels, with positive Y down (<c>float2</c>).</summary>
    public const string Jitter = "jitter";
    /// <summary>The number of preceding rendered samples in the current history epoch (<c>uint</c>).</summary>
    public const string HistoryFrames = "historyFrames";
    /// <summary>The live jitter cycle and moving saturation weight in samples for a temporal view, zero when the
    /// view keeps no temporal history (<c>uint</c>).</summary>
    public const string Temporal = "temporal";
    /// <summary>The pass-group value set to one while a temporal view settles from a change that moved only draws it shows,
    /// the shadow layers it reads or the lights (<c>SdfTemporalHistory.Moving</c>): the resolve then restarts the window and
    /// the history of a still pixel whose phase changed, which a shadow, a body or a light's pool carried across it leaves
    /// (<c>uint</c>).</summary>
    public const string TemporalMoved = "temporalMoved";
    /// <summary>The pass-group value holding a trailing view's trail (<c>SdfViewTrail</c>): x the share of the surface that
    /// stood at a pixel the resolve keeps when the pixel uncovers another, zero for a view that keeps no trail, and y the
    /// share of a trail one render keeps, from the trail's half-life and the time since the view's preceding render
    /// (<c>float2</c>). The instance's temporal values, written after the frame values, so no signature reads it.</summary>
    public const string HistoryTrail = "historyTrail";
    /// <summary>The pass-group value holding the view's clip (<c>SdfViewClip</c>): the volume about the view's centre ray
    /// whose surfaces the mesh raster discards, x its depth along the forward axis from the eye, zero for a view that
    /// clips nothing, y its radius at the eye and z the radius it gains a unit of depth. Positive w starts the
    /// residency horizon fade. Negative w gives the negated distance to full first-landing haze. All use world units
    /// (<c>float4</c>).</summary>
    public const string ViewClip = "viewClip";
    /// <summary>The pass-group value holding the forward distance of the view camera's own near plane, in world units,
    /// zero for a camera whose image begins at its eye (<c>float</c>).</summary>
    public const string NearDistance = "nearDistance";
    /// <summary>The nearest forward distance, in world units, a view's surfaces are rendered from: the mesh pass's
    /// reversed-Z depth needs a positive near, so a camera whose own near (<see cref="NearDistance"/>) is nearer is
    /// rendered from this one. The kernels read it as <c>SDF_MINIMUM_NEAR</c>, which <c>SdfIsaHlsl</c> generates from this
    /// value.</summary>
    public const float MinimumNear = 0.02f;
    /// <summary>The pass-group value holding the depth, in world units, at which every camera march ends
    /// (<c>float</c>).</summary>
    public const string FarDistance = "farDistance";
    /// <summary>The pass-group value holding the debug view mode, an index into the debug view names; zero renders the
    /// final image (<c>uint</c>).</summary>
    public const string DebugMode = "debugMode";
    /// <summary>The pass-group value holding the lights the lights table holds this frame, resident screen and emitter
    /// face lights included (<c>uint</c>).</summary>
    public const string LightCount = "lightCount";
    /// <summary>The pass-group value holding the frame's own lights before the resident screens' and emitter faces'
    /// face lights (<c>uint</c>), where the glass light list stops.</summary>
    public const string FrameLightCount = "frameLightCount";
    /// <summary>The pass-group value holding the analytic occluders the occluders table holds this frame, at most its
    /// records (<c>uint</c>).</summary>
    public const string OccluderCount = "occluderCount";
    /// <summary>The pass-group value holding the analytic occluders the view shades, one bit a record of the occluders
    /// table, which <c>SdfLightSelection</c> chooses by whether each occluder's reach meets what the view shows
    /// (<c>uint4</c>).</summary>
    public const string OccluderMask = "occluderMask";
    /// <summary>The pass-group value holding the directional lights the view shades among the lights table's first 128,
    /// one bit a light, which <c>SdfLightSelection</c> chooses (<c>SdfViewLights</c>) and a pixel walking its view's
    /// selection visits (<c>sdfLightNext</c>) (<c>uint4</c>).</summary>
    public const string DirectionalLightMask = "directionalLightMask";
    /// <summary>The pass-group value holding the lights of every other kind the view shades among the lights table's first
    /// 128, one bit a light: the shading walk's ranged side (<c>SdfLightSidesRanged</c>), rim lights among them
    /// (<c>uint4</c>).</summary>
    public const string RangedLightMask = "rangedLightMask";
    /// <summary>The untiled view's shared lights in walk order, four one-based byte indices per word.</summary>
    public const string ViewBlendLights = "viewBlendLights";
    /// <summary>The membership mask of <see cref="ViewBlendLights"/> in the view's light table.</summary>
    public const string ViewLightShares = "viewLightShares";
    /// <summary>The pass-group value holding the view's exposure: the multiplier, per nit, its composite maps the
    /// luminance it shades to the display by before its display pass, and the display-referred terms (an ink line, the editor
    /// grid, an unbound screen's glass) are divided by (<c>float</c>).</summary>
    public const string Exposure = "exposure";
    /// <summary>The pass-group value holding the scale the view's stored light carries (<c>SdfPhotometry.StoredLightScale</c>):
    /// the views, glass and resolve passes store luminance in nits times it in their half-float images, and the composite
    /// divides it out before applying <see cref="Exposure"/>, so light far past the half-float range in nits (a star's
    /// surface) still fits (<c>float</c>).</summary>
    public const string LightScale = "lightScale";
    /// <summary>The measurement lever selecting admitted shading programs rather than legacy material layers.</summary>
    public const string ShadePrograms = "shadePrograms";
    /// <summary>The world default's owned code and runtime-parameter ranges in the appearance words.</summary>
    public const string ShadeDefault = "shadeDefault";
    /// <summary>The first vector of the view's own shade bindings in the appearance words (<c>SdfViewShade</c>): two
    /// vectors a material, standing for the material's rows 32 and 33 (its program's range, then its shadow demand, reads
    /// and readiness), so every surface the view shows wears the program the view binds it to; zero for a view that wears
    /// its materials' own (<c>uint</c>).</summary>
    public const string ShadeView = "shadeView";
    /// <summary>The first vector of the view's gloss table in the appearance words (<c>SdfShadeGlossTable</c>): one vector a
    /// material, standing for the material's row 23 (the glossiest point its surface can take under the program it wears),
    /// where the view binds its materials a program of its own or a world default shades a material without one; zero for
    /// a view that reads each material's row (<c>uint</c>).</summary>
    public const string ShadeGloss = "shadeGloss";
    /// <summary>The world default's canonical 256-bit identity, carried as two uint4 rows.</summary>
    public const string ShadeIdentity = "shadeIdentity";
    /// <summary>The default's conservative shadow demand, including unassigned base wrap.</summary>
    public const string ShadeDemand = "shadeDemand";
    /// <summary>The world's default style's mode (<c>SdfShadeStyle.Mode</c>, a material's row 22 alike), negative while every
    /// style is suppressed (<c>float</c>).</summary>
    public const string StyleMode = "styleMode";
    /// <summary>The display pixels one of the view's render pixels spans, the unit a shade program's widths are in
    /// (<c>surface.pixel</c>, the <c>edge.*</c> distances), then the height that ratio was taken from when the view
    /// renders into an image apart from the output (<c>SdfViewSnapshot.DemandHeight</c>), so a signature built without
    /// the render extent still moves with it (<c>float2</c>).</summary>
    public const string DisplayPixels = "displayPixels";
    /// <summary>Whether a program of the frame reads an <c>edge.*</c> distance (<c>SdfShadeReads.Edges</c>), so the
    /// view searches for edges (<c>sdf-views-filter.hlsli</c>); a view of a frame none does searches nothing
    /// (<c>uint</c>).</summary>
    public const string InkEdges = "inkEdges";
    /// <summary>The pass-group value holding the power the composite raises <see cref="Exposure"/> to before applying it
    /// to the view's output (<c>float</c>): one for a view the display shows, and the opening's authored
    /// <c>windowAdaptation</c> (zero by default) for a view that publishes its luminance for a window onto it, whose
    /// consumer applies the rest of its own exposure.</summary>
    public const string ExposeShare = "exposeShare";
    /// <summary>The pass-group value holding the share of the sky the air about the view's camera sees open, in [0, 1],
    /// which scales the sky's and the light-casting bodies' in-scatter into its atmosphere, so a closed room's air is not
    /// lit by the sky outside it; zero until the view's camera sample of its current shot is known (<c>float</c>).</summary>
    public const string AirLight = "airLight";
    /// <summary>The pass-group value holding the luminance, in nits, the view's meter read about its camera, which the
    /// local adaptation measures each surface's surroundings against; zero while the meter has no reading
    /// (<c>float</c>).</summary>
    public const string MeterLuminance = "meterLuminance";
    /// <summary>The pass-group rows holding the light the view's meter sample receives along each of its six axes (+X,
    /// -X, +Y, -Y, +Z, -Z), RGB in nits, with W one once the meter has read and zero before (six <c>float4</c>): the
    /// light a surface no published probe answers reads, as one probe at the camera.</summary>
    public const string MeterLight = "meterLight";
    /// <summary>The pass-group value holding the share of the local adaptation, in [0, 1] (<c>SdfExposure.Local</c>):
    /// how far the composite moves each surface's exposure from the view's toward the one its surroundings in the
    /// irradiance volume would meter (<c>float</c>).</summary>
    public const string LocalAdaptation = "localAdaptation";
    /// <summary>The pass-group value holding the assumed scene reflectance for local adaptation and curvature reference
    /// white (<c>SdfExposure.LocalReflectance</c>, default 0.18 middle grey) (<c>float</c>).</summary>
    public const string LocalReflectance = "localReflectance";
    /// <summary>The pass-group value holding the maximum stops local adaptation shifts a surface's exposure either way
    /// (<c>SdfExposure.LocalRange</c>) (<c>float</c>).</summary>
    public const string LocalAdaptationRange = "localAdaptationRange";
    /// <summary>The pass-group value holding the brightest luminance, in nits, of the sky the lighting sees, which the
    /// local adaptation scales the view's sky share by so that it reaches display white (<c>SdfExposure.SkyPeakTarget</c>)
    /// rather than clipping; zero scales nothing (<c>float</c>).</summary>
    public const string SkyPeakLuminance = "skyPeakLuminance";
    /// <summary>The pass-group value holding the flow clock: the presented time reduced by the flow layer's clock period,
    /// over that period, in [-1/2, 1/2] (<c>SdfFlow.Clock</c>), integrated on the host from the frame's presented tick
    /// so no kernel reads a clock; zero for a frame whose program carries no flow layer (<c>float</c>).</summary>
    public const string FlowClock = "flowClock";
    /// <summary>The pass-group value holding the world's four render lanes (<c>SdfLanes</c> 4 to 7), resolved on the host
    /// from <c>render.lanes</c> against the frame's presented state; zero where the world authors none. The one way a
    /// world lane enters the kernels, read through <c>sdfLane</c> (<c>frame/sdf-lanes.hlsli</c>) (<c>float4</c>).</summary>
    public const string WorldLanes = "worldLanes";
    /// <summary>The stable shadow slots' light indices; an empty slot holds −1 (<c>int4</c>).</summary>
    public const string ShadowSlots = "shadowSlots";
    /// <summary>The stable slot each shadow role is held by (<c>SdfLights.RoleSlot</c>): x the primary role's, which carries
    /// the near and far cascades, y the secondary's; −1 where no slot holds the role, and zw −1 (<c>int4</c>).</summary>
    public const string ShadowRoles = "shadowRoles";
    /// <summary>The configured stable shadow slot count (<c>uint</c>).</summary>
    public const string ShadowSlotCount = "shadowSlotCount";
    /// <summary>The active incoming shadow march count (<c>uint</c>).</summary>
    public const string ShadowFadeCount = "shadowFadeCount";
    /// <summary>The pass-group value holding the curvature shading's cavity-darkening gain (<c>float</c>).</summary>
    public const string CurvatureCavity = "curvatureCavity";
    /// <summary>The pass-group value holding the curvature shading's rim gain (<c>float</c>).</summary>
    public const string CurvatureRim = "curvatureRim";
    /// <summary>The pass-group value holding the curvature shading's ink outline gain (<c>float</c>).</summary>
    public const string CurvatureInk = "curvatureInk";
    /// <summary>The pass-group value holding the curvature magnitude at which the ink outline starts (<c>float</c>).</summary>
    public const string CurvatureInkLow = "curvatureInkLow";
    /// <summary>The pass-group value holding the curvature magnitude at which the ink outline saturates
    /// (<c>float</c>).</summary>
    public const string CurvatureInkHigh = "curvatureInkHigh";
    /// <summary>The pass-group value holding the ink outline's linear color (<c>float3</c>).</summary>
    public const string CurvatureInkColor = "curvatureInkColor";
    /// <summary>The pass-group value holding the view's grid flags: bit 0 the world grid on the working plane, bit 1 the
    /// object grid, bit 2 the world grid projected onto every surface (<c>uint</c>).</summary>
    public const string GridFlags = "gridFlags";
    /// <summary>The pass-group value holding the working plane's height the world grid draws on, in world units
    /// (<c>float</c>).</summary>
    public const string GridPlaneY = "gridPlaneY";
    /// <summary>The pass-group value holding the grid's line width in output pixels (<c>float</c>).</summary>
    public const string GridLineWidth = "gridLineWidth";
    /// <summary>The pass-group value holding how many minor lines lie between the grid's major lines, at most one drawing
    /// every line alike (<c>float</c>).</summary>
    public const string GridMajorEvery = "gridMajorEvery";
    /// <summary>The pass-group value holding the distance from the view the world grid fades out at, in world units, zero
    /// for no fade (<c>float</c>).</summary>
    public const string GridReach = "gridReach";
    /// <summary>The pass-group value holding the world grid's line color, display-referred linear, and in <c>w</c> how far a
    /// line covers the pixel under it (<c>float4</c>).</summary>
    public const string GridWorldColor = "gridWorldColor";
    /// <summary>The pass-group value holding the object grid's line color, display-referred linear, and in <c>w</c> how far a
    /// line covers the pixel under it (<c>float4</c>).</summary>
    public const string GridObjectColor = "gridObjectColor";
    /// <summary>The pass-group value holding the grid cursor: its centre in the view's world space and in <c>w</c> the
    /// radius of its ring in world units, zero drawing none (<c>float4</c>).</summary>
    public const string GridCursor = "gridCursor";
    /// <summary>The pass-group value holding the grid cursor's color, display-referred linear, and in <c>w</c> how far it
    /// covers the pixel under it (<c>float4</c>).</summary>
    public const string GridCursorColor = "gridCursorColor";
    /// <summary>The pass-group value holding the grid mark, a second ring that stays on what the view's seat selected:
    /// its centre in the view's world space and in <c>w</c> the radius of its ring in world units, zero drawing none
    /// (<c>float4</c>).</summary>
    public const string GridMark = "gridMark";
    /// <summary>The pass-group value holding the grid mark's color, display-referred linear, and in <c>w</c> how far it
    /// covers the pixel under it (<c>float4</c>).</summary>
    public const string GridMarkColor = "gridMarkColor";
    /// <summary>The pass-group value holding the world grid's pitch on its own X, Y and Z, in world units, zero disabling an axis
    /// (<c>float3</c>).</summary>
    public const string GridWorldPitch = "gridWorldPitch";
    /// <summary>The pass-group value holding the world grid's origin in the view's world space: the origin of the world the
    /// lattice belongs to (<c>float3</c>).</summary>
    public const string GridWorldOrigin = "gridWorldOrigin";
    /// <summary>The pass-group value holding the world grid's orientation quaternion in the view's world space, xyzw, identity
    /// for the world the view draws (<c>float4</c>).</summary>
    public const string GridWorldFrame = "gridWorldFrame";
    /// <summary>The pass-group value holding the object grid's reference origin in world space (<c>float3</c>).</summary>
    public const string GridObjectOrigin = "gridObjectOrigin";
    /// <summary>The pass-group value holding the object grid's pitch on its reference X, Y and Z, zero disabling an axis
    /// (<c>float3</c>).</summary>
    public const string GridObjectPitch = "gridObjectPitch";
    /// <summary>The pass-group value holding the object grid's reference orientation quaternion, xyzw
    /// (<c>float4</c>).</summary>
    public const string GridObjectFrame = "gridObjectFrame";
    /// <summary>The pass-group value holding the object grid's patch radius in reference-local units, zero disabling it
    /// (<c>float</c>).</summary>
    public const string GridObjectPatchRadius = "gridObjectPatchRadius";
    /// <summary>The pass-group value placing the field view's slicing plane (<c>Puck.SdfVm.SdfFieldView</c>), read by its
    /// kind (<see cref="FieldStyle"/>): an axis plane's unit normal and its offset along it, in metres; a camera plane's
    /// distance ahead of the eye in <c>w</c>; an eye plane's height above the eye in <c>w</c>; a pointer plane's unit normal,
    /// or zero to face the camera (<c>float4</c>).</summary>
    public const string FieldPlane = "fieldPlane";
    /// <summary>The pass-group value styling the field view's slicing plane: its band spacing in metres, its opacity, its
    /// kind (zero for no plane, then axis, camera, eye and pointer, <c>Puck.SdfVm.SdfFieldPlaneKind</c>) and its panel (zero
    /// for the distance, one for the gradient, two for both, <c>Puck.SdfVm.SdfFieldPanel</c>) (<c>float4</c>).</summary>
    public const string FieldStyle = "fieldStyle";
    /// <summary>The pass-group value the field pass reads beside its entries: how many entries <see cref="FieldEntries"/>
    /// holds, and the pointer's position in the view as a share of its width and height, negative for none
    /// (<c>float4</c>).</summary>
    public const string FieldScope = "fieldScope";
    /// <summary>The pass-group value set to one to skip the soft-shadow march (<c>uint</c>).</summary>
    public const string DisableSoftShadows = "disableSoftShadows";
    /// <summary>The pass-group value set to one to skip ambient occlusion (<c>uint</c>).</summary>
    public const string DisableAmbientOcclusion = "disableAmbientOcclusion";
    /// <summary>The world radius, strength and distance share of screen-space obscurance.</summary>
    public const string AmbientObscurance = "ambientObscurance";
    /// <summary>The surface and glass shading sample rates and tap budgets: packed AO rate/samples in x, packed shadow
    /// search rate/taps in y, packed shadow filter/glass frost taps in z, and contact-hardening texels as float bits in w
    /// (<c>uint4</c>).</summary>
    public const string SurfaceQuality = "surfaceQuality";
    /// <summary>The edge, in render pixels, of one surface-pass workgroup (<c>SDF_SURFACE_TILE_EDGE</c>).</summary>
    public const uint SurfaceTileEdge = 16;
    /// <summary>The screen standby colour and key-light share.</summary>
    public const string ScreenStandby = "screenStandby";
    /// <summary>The pass-group value set to one to publish premultiplied geometry color and coverage without background sky
    /// (<c>uint</c>), for a far sky layer.</summary>
    public const string GeometryOnly = "geometryOnly";
    /// <summary>The pass-group value holding the view's screen fidelity, from 0 to 1 (<c>float</c>): the share of a
    /// screen's own pixels that reaches the view untouched, past the display's authored treatment and the world's atmosphere. A
    /// seat framing the screen it engaged carries its ease's weight here, so at 1 a framed picture is its source scaled;
    /// every other view carries 0.</summary>
    public const string ScreenFidelity = "screenFidelity";
    /// <summary>The pass-group value holding, for each screen the view samples, the part of the screen's glass its
    /// source's image spans (<c>float4[ScreenSourceCount]</c>: left, top, right and bottom in the glass's image
    /// coordinates): a window whose frustum was fitted to the part of the glass its viewer sees renders that part alone,
    /// and the screen shading maps the image there. The unit rectangle for every other screen.</summary>
    public const string ScreenWindows = "screenWindows";
    /// <summary>The view-local stamp fade: first transform slot, slot count and opacity.</summary>
    public const string StampFade = "stampFade";
    /// <summary>The view-local preview (<c>SdfPreview</c>): the first transform slot and slot count of the preview draws
    /// this view shows, their opacity, and how far their color is replaced by <see cref="PreviewTint"/>
    /// (<c>float4</c>).</summary>
    public const string Preview = "preview";
    /// <summary>The color the view's preview draws are tinted toward, display-referred linear (<c>float3</c>).</summary>
    public const string PreviewTint = "previewTint";
    /// <summary>The view-local pose overlay: first transform slot, slot count and first overlay row, each a whole number
    /// (<c>SdfPoseOverlay</c>), then the first vertex of the pose set posed through it in the posed vertices
    /// (<see cref="MeshPosed"/>).</summary>
    public const string PoseOverlay = "poseOverlay";
    /// <summary>The program word stream.</summary>
    public const string ProgramWords = "sdfWords";
    /// <summary>The dynamic-transform table, three float4 rows per slot.</summary>
    public const string DynamicTransforms = "sdfDynamicTransforms";
    /// <summary>The preceding consumed frame's rigid transforms, copied entirely on the device.</summary>
    public const string PreviousDynamicTransforms = "sdfPreviousDynamicTransforms";
    /// <summary>The preceding consumed frame's mesh matrices, four float4 rows per draw.</summary>
    public const string PreviousMeshTransforms = "sdfPreviousMeshTransforms";
    /// <summary>The preceding rendered camera: position and validity, right and tangent, up and aspect, forward,
    /// extent, and near distance with jittered frustum offset. Forward W holds the preceding flow clock.</summary>
    public const string PreviousView = "previousView";
    /// <summary>The preceding rendered view's world render lanes for flow deformation.</summary>
    public const string PreviousFlowLanes = "previousFlowLanes";
    /// <summary>The bake lattices' instance masks, read by the bake.</summary>
    public const string InstanceMasks = "sdfInstanceMasks";
    /// <summary>The bake lattices' instance masks, written by the mask pass.</summary>
    public const string InstanceMasksWritten = "sdfInstanceMasksRW";
    /// <summary>The visibility records, read by views, the resolve and the composite.</summary>
    public const string VisibilityRecords = "sdfVisibilityRecords";
    /// <summary>The visibility records, written by the surface pass.</summary>
    public const string VisibilityRecordsWritten = "sdfVisibilityRecordsRW";
    /// <summary>The surface pass's per-draw thinning comparison for this view.</summary>
    public const string DrawThinning = "sdfDrawThinning";
    /// <summary>The writable binding of <see cref="DrawThinning"/>.</summary>
    public const string DrawThinningWritten = "sdfDrawThinningRW";
    /// <summary>The two words naming the current frame of per-view draw thinning.</summary>
    public const string DrawThinningFrame = "drawThinningFrame";
    /// <summary>The frame number and draw count before the comparison bits.</summary>
    public const uint DrawThinningHeaderWords = 13u;
    /// <summary>The image a pass writes its color to: the lit image views shades, the resolved lit image the resolve
    /// writes, and the view's output the composite writes.</summary>
    public const string Output = "output";
    /// <summary>The screen-surface table, three float4 rows per screen slot.</summary>
    public const string ScreenSurfaces = "screenSurfaces";
    /// <summary>The screen-mapping table, seven float4 rows per screen slot: the draw form of the mapping each screen
    /// publishes (<c>SourceMapping.Draw</c>), which the screen shading draws its face from, and the screen's state,
    /// whether its source is bound, the sampler it reads through, and whether it emits into the consuming world.</summary>
    public const string ScreenMappings = "screenMappings";
    /// <summary>The acquired-image reduction: one float4 a screen slot, its pixel-weighted whole-image mean and the
    /// direct-light gain.</summary>
    public const string ScreenLights = "sdfScreenLights";
    /// <summary>The glyph decal table.</summary>
    public const string DecalCells = "sdfDecalCells";
    /// <summary>The sampled fields' values a mesh bake job reads: a directory of one word per handle
    /// (<c>Puck.SignedDistance.SdfProgram.SampledFields</c>), each the word its snapshot starts at or <c>0xFFFFFFFF</c> for
    /// none, then the snapshots' voxel distances as float bits. Each bake job binds its own, written from the snapshots
    /// its groups hashed; the tables bind a filler.</summary>
    public const string SampledValues = "sdfSampledValues";
    /// <summary>The frame's sampled values the render passes read at draw time: a directory of one word per handle of the
    /// frame's program, each the word its entry starts at or <c>0xFFFFFFFF</c> for none, then the entries (a height
    /// field's header and its heights this frame and the frame before, <c>Puck.SdfVm.SdfFrameSampled</c>). The tables
    /// write it from the frame's sampled set, owing only the words that moved; the mesh bake never reads it.</summary>
    public const string FrameSampled = "sdfFrameSampled";
    /// <summary>The field view's entries, <see cref="FieldEntryRows"/> rows each (<c>Puck.SdfVm.SdfFieldEntries</c>): every
    /// run of program instances the field pass walks as one, each with the frame it is evaluated in and the object it
    /// belongs to. The tables write it only while a view shows a field view.</summary>
    public const string FieldEntries = "sdfFieldEntries";
    /// <summary>The bounded-volume table.</summary>
    public const string Volumes = "sdfVolumes";
    /// <summary>The presentation's mesh region as a stream of words: the positions, triangle materials and indices a
    /// draw's record addresses, every residency's meshes in one buffer.</summary>
    public const string MeshRegion = "sdfMeshRegion";
    /// <summary>A residency's draw records as a stream of words, one record a draw (<c>SdfMeshRecord</c>), whose word
    /// offsets address the mesh region (<see cref="MeshRegion"/>). A reader that keeps both in one buffer binds it at
    /// both members.</summary>
    public const string MeshDrawRecords = "sdfMeshDraws";
    /// <summary>A residency's look entries as a stream of words, one entry a piece slot of a look's owner
    /// (<c>SdfMeshRecord</c>'s entry layout), which a draw record names (<c>SDF_MESH_ENTRY_WORD</c>) and whose word offsets
    /// address the mesh region (<see cref="MeshRegion"/>).</summary>
    public const string MeshEntries = "sdfMeshEntries";
    /// <summary>A residency's pose table as a stream of words (<c>SdfMeshPosed</c>): each draw's first vertex in a pose set
    /// of the posed vertices, or none for a rigid draw, then the pose kernel's jobs.</summary>
    public const string MeshPoseTable = "sdfMeshPoseTable";
    /// <summary>A residency's posed vertices, two words an element and two elements a vertex (<c>SdfMeshPosed</c>):
    /// every skinned or displaced draw's vertices under the frame's transforms, a set of them for each pose overlay the
    /// frame's views read, which every reader of such a draw's vertex fetches in place of posing it.</summary>
    public const string MeshPosed = "sdfMeshPosed";
    /// <summary>The pose kernel's writable binding of <see cref="MeshPosed"/>.</summary>
    public const string MeshPosedWritten = "sdfMeshPosedRW";
    /// <summary>A residency's still words (<c>SdfMeshStill</c>): for every staged draw, whether it stands where the preceding
    /// consumed frame placed it, which every reader of a draw's motion reads.</summary>
    public const string MeshDrawStill = "sdfMeshDrawStill";
    /// <summary>The still kernel's writable binding of <see cref="MeshDrawStill"/>.</summary>
    public const string MeshDrawStillWritten = "sdfMeshDrawStillRW";
    /// <summary>The mesh visibility target the mesh pass draws and the surface pass reads: per pixel the ray parameter, the
    /// draw index plus one (zero where no mesh covers it) and the triangle.</summary>
    public const string MeshVisibility = "meshVisibility";
    /// <summary>The glyph atlas.</summary>
    public const string GlyphAtlas = "sdfGlyphAtlas";
    /// <summary>The mesh depth pyramid the surface pass's occlusion reads, which the pyramid pass writes through
    /// <see cref="MeshPyramidWritten"/>: levels one up of the mesh visibility target, each texel an actual pixel's ray
    /// parameter and coordinate (<c>frame/sdf-mesh-pyramid.hlsli</c>).</summary>
    public const string MeshPyramid = "sdfMeshPyramid";
    /// <summary>The pyramid pass's writable binding of <see cref="MeshPyramid"/>.</summary>
    public const string MeshPyramidWritten = "sdfMeshPyramidRW";
    /// <summary>The screen sources: one sampled image per screen, indexed by screen index.</summary>
    public const string ScreenSources = "screenSources";
    /// <summary>The length of <see cref="ScreenSources"/>: the screen slots a residency holds, the members of one slot mask
    /// (<see cref="Puck.Maths.BitWords.MaskBits"/>).</summary>
    public const int ScreenSourceCount = Puck.Maths.BitWords.MaskBits;
    /// <summary>The package's samplers, one per filter, indexed by the filter's value (<see cref="GpuSamplerFilter"/>): a
    /// screen samples its source through the one its row chooses, and the glyph atlas through the nearest one.</summary>
    public const string Samplers = "samplers";
    /// <summary>The length of <see cref="Samplers"/>: one sampler per <see cref="GpuSamplerFilter"/>.</summary>
    public const uint SamplerCount = 2;
    /// <summary>The bytes of one visibility record: the eight words <c>sdf-visibility.hlsli</c> lays out
    /// (<c>SdfVisibilityWords</c>), which the records hold pixel after pixel.</summary>
    public const int VisibilityRecordByteLength = (8 * sizeof(uint));
    /// <summary>The bytes the visibility storage holds for each pixel: its record, its word of the tint plane that follows
    /// every record (the key light's transmitted colour, <c>sdfVisibilityTintWord</c>), its word of the barycentric plane
    /// after that (a hit's weights of its posed triangle, <c>sdfVisibilityBarycentricWord</c>), and its two words of the
    /// motion plane after that (a hit's displacement since the preceding frame, <c>sdfVisibilityMotionWord</c>).</summary>
    public const int VisibilityPixelByteLength = (VisibilityRecordByteLength + (4 * sizeof(uint)));
    /// <summary>The format of the mesh visibility target: per pixel the ray parameter, the draw index plus one and the
    /// triangle, each a whole number a float holds exactly.</summary>
    public const GpuPixelFormat MeshTargetFormat = GpuPixelFormat.R32G32B32A32Float;
    /// <summary>The format of the mesh pass's reversed-Z depth attachment.</summary>
    public const GpuPixelFormat MeshDepthFormat = GpuPixelFormat.D32Float;
    /// <summary>The depth the mesh pass clears its depth attachment to: zero, the reversed-Z far plane at infinity.</summary>
    public const float MeshClearDepth = 0f;

    /// <summary>Gets the mesh pass's depth attachment: cleared to <see cref="MeshClearDepth"/> and stored, since the
    /// pass's second occlusion phase draws over its first's depth; the one statement of its clear that the pass's render
    /// pass and the depth image the node creates for it share.</summary>
    public static GpuDepthAttachment MeshDepthAttachment { get; } = new(
        ClearDepth: MeshClearDepth,
        Format: MeshDepthFormat,
        Load: GpuAttachmentLoad.Clear,
        Store: GpuAttachmentStore.Store
    );
    /// <summary>Gets a shadow cascade's depth attachment: cleared to <see cref="MeshClearDepth"/>, which reads as the
    /// cascade's far plane where nothing was drawn, and stored, since the surface pass samples it.</summary>
    public static GpuDepthAttachment MeshShadowDepthAttachment { get; } = MeshDepthAttachment;

    /// <summary>The name the fragment's output port version takes: the view's color, which the composite writes from the
    /// sky's runs and the lit image.</summary>
    public const string Color = "color";

    /// <summary>Gets the values every pass of the fragment reads from its pass block beside the extent, which the mesh
    /// pass's interface shares so its block lies alike: the world values, the view, the frame's levers, its light count
    /// and shadow slot table, and its curvature shading. The lights and the sky are World-group tables the SDF engine's
    /// kernel interface adds (<c>SdfKernelInterfaces</c>), bound only by the passes that read them.</summary>
    public static IReadOnlyList<ShaderInterfaceMember> Values { get; } = [
        Value(name: ViewsRate, type: ShaderValueType.Uint4),
        Value(name: ViewsRateBounds, type: ShaderValueType.Float4),
        Value(name: ViewsRateTone, type: ShaderValueType.Float4),
        Value(name: ViewsRateToe, type: ShaderValueType.Float),
        Value(name: IndirectSources, type: ShaderValueType.Uint),
        Value(name: IndirectSourceGains, type: ShaderValueType.Float4),
        Value(name: IndirectApply, type: ShaderValueType.Float4),
        Value(name: IndirectContact, type: ShaderValueType.Float),
        Value(name: ImageExtent, type: ShaderValueType.Uint2),
        Value(name: MeshDraws, type: ShaderValueType.Uint),
        Value(name: MeshEntryCount, type: ShaderValueType.Uint),
        Value(name: ScreenCount, type: ShaderValueType.Uint),
        Value(name: ViewBase, type: ShaderValueType.Uint),
        Value(name: ViewportCount, type: ShaderValueType.Uint),
        Value(name: ViewPosition, type: ShaderValueType.Float3),
        Value(name: ThinViewer, type: ShaderValueType.Float4),
        Value(name: ViewRight, type: ShaderValueType.Float3),
        Value(name: ViewUp, type: ShaderValueType.Float3),
        Value(name: ViewForward, type: ShaderValueType.Float3),
        Value(name: TanHalfFieldOfView, type: ShaderValueType.Float),
        Value(name: AspectRatio, type: ShaderValueType.Float),
        Value(name: FrustumOffset, type: ShaderValueType.Float2),
        Value(name: Jitter, type: ShaderValueType.Float2),
        Value(name: HistoryFrames, type: ShaderValueType.Uint),
        Value(name: Temporal, type: ShaderValueType.Uint),
        Value(name: TemporalMoved, type: ShaderValueType.Uint),
        Value(name: HistoryTrail, type: ShaderValueType.Float2),
        ShaderInterfaceMember.Value(group: ShaderInterfaceGroup.Pass, length: 6, name: PreviousView, type: ShaderValueType.Float4),
        Value(name: PreviousFlowLanes, type: ShaderValueType.Float4),
        Value(name: NearDistance, type: ShaderValueType.Float),
        Value(name: ViewClip, type: ShaderValueType.Float4),
        Value(name: FarDistance, type: ShaderValueType.Float),
        Value(name: DebugMode, type: ShaderValueType.Uint),
        Value(name: DebugOptions, type: ShaderValueType.Float4),
        Value(name: LightCount, type: ShaderValueType.Uint),
        Value(name: FrameLightCount, type: ShaderValueType.Uint),
        Value(name: OccluderCount, type: ShaderValueType.Uint),
        Value(name: OccluderMask, type: ShaderValueType.Uint4),
        Value(name: DirectionalLightMask, type: ShaderValueType.Uint4),
        Value(name: RangedLightMask, type: ShaderValueType.Uint4),
        Value(name: ViewBlendLights, type: ShaderValueType.Uint2),
        Value(name: ViewLightShares, type: ShaderValueType.Uint),
        Value(name: Exposure, type: ShaderValueType.Float),
        Value(name: LightScale, type: ShaderValueType.Float),
        Value(name: ShadePrograms, type: ShaderValueType.Uint),
        Value(name: ShadeDefault, type: ShaderValueType.Uint4),
        Value(name: ShadeView, type: ShaderValueType.Uint),
        Value(name: ShadeGloss, type: ShaderValueType.Uint),
        // A shade program's identity: one uint4 per 16 bytes of its identity key.
        ShaderInterfaceMember.Value(group: ShaderInterfaceGroup.Pass, length: (Puck.Maths.IdentityKeyBuilder.SizeInBytes / 16), name: ShadeIdentity, type: ShaderValueType.Uint4),
        Value(name: ShadeDemand, type: ShaderValueType.Float4),
        Value(name: ShadeBinWidths, type: ShaderValueType.Uint4),
        Value(name: StyleMode, type: ShaderValueType.Float),
        Value(name: DisplayPixels, type: ShaderValueType.Float2),
        Value(name: InkEdges, type: ShaderValueType.Uint),
        Value(name: WorldLanes, type: ShaderValueType.Float4),
        Value(name: ExposeShare, type: ShaderValueType.Float),
        Value(name: AirLight, type: ShaderValueType.Float),
        Value(name: MeterLuminance, type: ShaderValueType.Float),
        ShaderInterfaceMember.Value(group: ShaderInterfaceGroup.Pass, length: 6, name: MeterLight, type: ShaderValueType.Float4),
        Value(name: LocalAdaptation, type: ShaderValueType.Float),
        Value(name: LocalReflectance, type: ShaderValueType.Float),
        Value(name: LocalAdaptationRange, type: ShaderValueType.Float),
        Value(name: SkyPeakLuminance, type: ShaderValueType.Float),
        Value(name: FlowClock, type: ShaderValueType.Float),
        Value(name: ShadowSlots, type: ShaderValueType.Int4),
        Value(name: ShadowRoles, type: ShaderValueType.Int4),
        Value(name: ShadowSlotCount, type: ShaderValueType.Uint),
        Value(name: ShadowFadeCount, type: ShaderValueType.Uint),
        Value(name: CurvatureCavity, type: ShaderValueType.Float),
        Value(name: CurvatureRim, type: ShaderValueType.Float),
        Value(name: CurvatureInk, type: ShaderValueType.Float),
        Value(name: CurvatureInkLow, type: ShaderValueType.Float),
        Value(name: CurvatureInkHigh, type: ShaderValueType.Float),
        Value(name: CurvatureInkColor, type: ShaderValueType.Float3),
        Value(name: GridFlags, type: ShaderValueType.Uint),
        Value(name: GridPlaneY, type: ShaderValueType.Float),
        Value(name: GridLineWidth, type: ShaderValueType.Float),
        Value(name: GridWorldPitch, type: ShaderValueType.Float3),
        Value(name: GridWorldOrigin, type: ShaderValueType.Float3),
        Value(name: GridWorldFrame, type: ShaderValueType.Float4),
        Value(name: GridObjectOrigin, type: ShaderValueType.Float3),
        Value(name: GridObjectPitch, type: ShaderValueType.Float3),
        Value(name: GridObjectFrame, type: ShaderValueType.Float4),
        Value(name: GridObjectPatchRadius, type: ShaderValueType.Float),
        Value(name: GridMajorEvery, type: ShaderValueType.Float),
        Value(name: GridReach, type: ShaderValueType.Float),
        Value(name: GridWorldColor, type: ShaderValueType.Float4),
        Value(name: GridObjectColor, type: ShaderValueType.Float4),
        Value(name: GridCursor, type: ShaderValueType.Float4),
        Value(name: GridCursorColor, type: ShaderValueType.Float4),
        Value(name: GridMark, type: ShaderValueType.Float4),
        Value(name: GridMarkColor, type: ShaderValueType.Float4),
        Value(name: FieldPlane, type: ShaderValueType.Float4),
        Value(name: FieldStyle, type: ShaderValueType.Float4),
        Value(name: FieldScope, type: ShaderValueType.Float4),
        Value(name: DisableSoftShadows, type: ShaderValueType.Uint),
        Value(name: DisableAmbientOcclusion, type: ShaderValueType.Uint),
        Value(name: AmbientObscurance, type: ShaderValueType.Float3),
        Value(name: SurfaceQuality, type: ShaderValueType.Uint4),
        Value(name: ScreenStandby, type: ShaderValueType.Float4),
        Value(name: GeometryOnly, type: ShaderValueType.Uint),
        Value(name: ScreenReflections, type: ShaderValueType.Uint),
        Value(name: ReflectionLeast, type: ShaderValueType.Float),
        Value(name: ScreenFidelity, type: ShaderValueType.Float),
        ShaderInterfaceMember.Value(group: ShaderInterfaceGroup.Pass, length: ScreenSourceCount, name: ScreenWindows, type: ShaderValueType.Float4),
        Value(name: StampFade, type: ShaderValueType.Float3),
        Value(name: Preview, type: ShaderValueType.Float4),
        Value(name: PreviewTint, type: ShaderValueType.Float3),
        Value(name: PoseOverlay, type: ShaderValueType.Uint4),
        ShaderInterfaceMember.Value(group: ShaderInterfaceGroup.Pass, length: (MeshShadowEntries * MeshShadowCascadeRows), name: MeshShadowCascades, type: ShaderValueType.Float4),
        Value(name: MeshShadowCount, type: ShaderValueType.Uint),
        Value(name: MeshShadowParameters, type: ShaderValueType.Float4),
        Value(name: MeshShadowSlopes, type: ShaderValueType.Float4),
        Value(name: MeshShadowRoles, type: ShaderValueType.Uint4),
        Value(name: MeshShadowTexels, type: ShaderValueType.Uint4),
        ShaderInterfaceMember.Value(group: ShaderInterfaceGroup.Pass, length: MeshShadowCascadeRows, name: MeshShadowCoverCamera, type: ShaderValueType.Float4),
        Value(name: MeshShadowCoverTexels, type: ShaderValueType.Uint),
        ShaderInterfaceMember.Value(group: ShaderInterfaceGroup.Pass, length: MeshIrradianceLevelCount, name: MeshIrradianceLevels, type: ShaderValueType.Int4),
        ShaderInterfaceMember.Value(group: ShaderInterfaceGroup.Pass, length: MeshIrradianceLevelCount, name: MeshIrradianceSpacings, type: ShaderValueType.Float4),
        Value(name: MeshIrradianceGeometry, type: ShaderValueType.Uint2),
        Value(name: DrawThinningFrame, type: ShaderValueType.Uint2),
        ShaderWorkCounters.RowMember,
        ShaderWorkCounters.DetailRowMember,
    ];
    /// <summary>Gets the World group's tables the field interpreter reads, which the mesh bake samples through: the program
    /// words, the dynamic transforms, the sampled values, the bake's point table, the glyph atlas and the samplers. They lead
    /// <see cref="Tables"/>, so their bindings are alike in every interface that holds the World group and a table added
    /// after them moves none of them: the bake kernels' bytecode keys the stored meshes, and a binding they read that
    /// moved would move that key (<see cref="BakeMembers"/>).</summary>
    public static IReadOnlyList<ShaderInterfaceMember> FieldTables { get; } = [
        Table(element: ShaderValueType.Uint4, name: ProgramWords),
        Table(element: ShaderValueType.Float4, name: DynamicTransforms),
        Table(element: ShaderValueType.Uint, name: SampledValues),
        Table(element: ShaderValueType.Float4, name: MeshBakePoints),
        WorldImage(name: GlyphAtlas),
        ShaderInterfaceMember.Sampler(
            group: ShaderInterfaceGroup.World,
            length: SamplerCount,
            name: Samplers
        ),
    ];
    /// <summary>Gets the World group's members: what every pass of every view reads alike, the residency's tables, the
    /// sampled-values filler, the glyph atlas and the samplers, which the residency binds as one set per upload ring slot, written
    /// once and again only when what it binds moves. The field's tables come first (<see cref="FieldTables"/>), and a new
    /// table goes after them.</summary>
    public static IReadOnlyList<ShaderInterfaceMember> Tables { get; } = [
        .. FieldTables,
        Table(element: ShaderValueType.Float4, name: PreviousDynamicTransforms),
        Table(element: ShaderValueType.Uint, name: PreviousMeshTransforms),
        Table(element: ShaderValueType.Float4, name: ScreenSurfaces),
        Table(element: ShaderValueType.Float4, name: ScreenMappings),
        Table(element: ShaderValueType.Float4, name: ScreenLights),
        Table(element: ShaderValueType.Uint4, name: DecalCells),
        Table(element: ShaderValueType.Float4, name: Volumes),
        Table(element: ShaderValueType.Uint, name: MeshRegion),
        Table(element: ShaderValueType.Uint, name: MeshIrradiance),
        Table(element: ShaderValueType.Uint, name: FrameSampled),
        Table(element: ShaderValueType.Uint, name: MeshDrawRecords),
        Table(element: ShaderValueType.Uint, name: MeshIrradianceLights),
    ];
    /// <summary>Gets the values the mesh bake's two kernels, the instance mask and the field sampler, read from their own
    /// pass block beside the extent: the live program's instance-mask width, the dispatch's lattices and their
    /// count, and the work-counter rows. No other part reads the first three, and the bake reads nothing else of the
    /// frame.</summary>
    public static IReadOnlyList<ShaderInterfaceMember> BakeValues { get; } = [
        Value(name: InstanceMaskWordCount, type: ShaderValueType.Uint),
        ShaderInterfaceMember.Value(group: ShaderInterfaceGroup.Pass, length: (MeshBakeBatch * MeshBakeLatticeRows), name: MeshBakeLattices, type: ShaderValueType.Uint4),
        Value(name: MeshBakeCount, type: ShaderValueType.Uint),
        ShaderWorkCounters.RowMember,
        ShaderWorkCounters.DetailRowMember,
    ];
    /// <summary>Gets what the mesh bake's two parts read, the mask and the sampler: a pass block of
    /// <see cref="BakeValues"/> alone, the instance masks one writes and the other reads, the bake's samples and the
    /// work counters, and the World group's members (<see cref="Tables"/>), so the parts bind the residency's World set
    /// as every other part does. The bake kernels' bytecode keys the stored meshes (<c>SdfMeshBakeIdentity</c>), so the
    /// pass group holds only what the bake reads: a value or resource another part gains leaves the bake's declarations,
    /// and with them its kernels, as they were.</summary>
    public static IReadOnlyList<ShaderInterfaceMember> BakeMembers { get; } = [
        .. BakeValues,
        Read(element: ShaderValueType.Uint, name: InstanceMasks),
        Written(element: ShaderValueType.Uint, name: InstanceMasksWritten),
        Written(element: ShaderValueType.Uint, name: MeshBakeSamplesWritten),
        ShaderWorkCounters.BufferMember,
        .. Tables,
    ];
    /// <summary>Gets what every compute pass of the fragment but the bake's reads (<see cref="BakeMembers"/>): from its
    /// pass group, beside the extent, the values (<see cref="Values"/>), the view's scratch, its output, the screens it
    /// shows, the mesh target, the residency's shared shadow layers and the work counters; and the World group's members
    /// (<see cref="Tables"/>).</summary>
    public static IReadOnlyList<ShaderInterfaceMember> Members { get; } = [
        .. Values,
        Read(element: ShaderValueType.Uint, name: VisibilityRecords),
        Written(element: ShaderValueType.Uint, name: VisibilityRecordsWritten),
        Written(element: ShaderValueType.Float, name: ReactivityWritten),
        Written(element: ShaderValueType.Uint2, name: SampleAirWritten),
        ShaderInterfaceMember.StorageImage(
            format: RenderGraphPackageCatalog.WorkingFormat,
            group: ShaderInterfaceGroup.Pass,
            name: Output,
            type: ShaderValueType.Float4
        ),
        ShaderInterfaceMember.SampledImage(
            group: ShaderInterfaceGroup.Pass,
            length: ScreenSourceCount,
            name: ScreenSources,
            type: ShaderValueType.Float4
        ),
        ShaderInterfaceMember.SampledImage(
            group: ShaderInterfaceGroup.Pass,
            name: MeshVisibility,
            type: ShaderValueType.Float4
        ),
        ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: MeshShadowNear, type: ShaderValueType.Float4),
        ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: MeshShadowFar, type: ShaderValueType.Float4),
        ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: MeshShadowSecond, type: ShaderValueType.Float4),
        ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: MeshShadowNearExit, type: ShaderValueType.Float4),
        ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: MeshShadowFarExit, type: ShaderValueType.Float4),
        ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: MeshShadowSecondExit, type: ShaderValueType.Float4),
        ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: MeshShadowDistant, type: ShaderValueType.Float4),
        ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: MeshShadowDistantExit, type: ShaderValueType.Float4),
        MeshShadowCoverMember,
        ShaderWorkCounters.BufferMember,
        Read(element: ShaderValueType.Uint, name: MeshShadowNearOptical),
        Read(element: ShaderValueType.Uint, name: MeshShadowFarOptical),
        Read(element: ShaderValueType.Uint, name: MeshShadowSecondOptical),
        Read(element: ShaderValueType.Uint, name: MeshShadowNearBlocks),
        Read(element: ShaderValueType.Uint, name: MeshShadowFarBlocks),
        Read(element: ShaderValueType.Uint, name: MeshShadowSecondBlocks),
        Read(element: ShaderValueType.Uint, name: MeshShadowDistantBlocks),
        Read(element: ShaderValueType.Uint, name: MeshPyramid),
        Written(element: ShaderValueType.Uint, name: MeshPyramidWritten),
        Read(element: ShaderValueType.Uint, name: ViewsFilterRecords),
        Written(element: ShaderValueType.Uint, name: ViewsFilterRecordsWritten),
        Read(element: ShaderValueType.Uint, name: ViewsProbeRecords),
        Written(element: ShaderValueType.Uint, name: ViewsProbeRecordsWritten),
        Read(element: ShaderValueType.Uint, name: ShadeTiles),
        Written(element: ShaderValueType.Uint, name: ShadeTilesWritten),
        Written(element: ShaderValueType.Uint, name: ShadeArgumentsWritten),
        Read(element: ShaderValueType.Uint, name: HistorySurface),
        Read(element: ShaderValueType.Uint, name: ViewsRateTiles),
        Written(element: ShaderValueType.Uint, name: ViewsRateTilesWritten),
        Read(element: ShaderValueType.Uint, name: ViewsProbeHistory),
        Written(element: ShaderValueType.Uint, name: ViewsProbeHistoryWritten),
        Read(element: ShaderValueType.Uint4, name: ViewsReflections),
        Written(element: ShaderValueType.Uint4, name: ViewsReflectionsWritten),
        ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: ReflectionHistory, type: ShaderValueType.Float4),
        Read(element: ShaderValueType.Uint, name: ReflectionDepth),
        Written(element: ShaderValueType.Uint, name: ReflectionDepthWritten),
        Written(element: ShaderValueType.Uint, name: ReflectionColorWritten),
        Written(element: ShaderValueType.Uint, name: FieldColorsWritten),
        // The glass probe lookup's nearest glass faces: the sums' layer lists, through the tiles' slot words.
        Read(element: ShaderValueType.Uint, name: GlassSums),
        Read(element: ShaderValueType.Uint, name: GlassTiles),
        Read(element: ShaderValueType.Uint2, name: ReflectionPixels),
        Written(element: ShaderValueType.Uint2, name: ReflectionPixelsWritten),
        Written(element: ShaderValueType.Uint, name: ReflectionTilesWritten),
        Read(element: ShaderValueType.Uint, name: DrawThinning),
        Written(element: ShaderValueType.Uint, name: DrawThinningWritten),
        .. Tables,
    ];
    /// <summary>Gets the fragment a native view runs as: one view's dispatch set, its scratch retained and counted, its
    /// one output the view's color. The mesh pass rasterizes the frame's mesh draws, the pyramid pass reduces the mesh target into the depth pyramid (<see cref="Parts.Pyramid"/>), the surface pass writes every pixel's visibility record from them (<see cref="Parts.Surface"/>), the probe
    /// lookup gathers the irradiance volume once a cell of <see cref="ViewsProbeRate"/> pixels (<see cref="Parts.ViewsProbes"/>),
    /// reusing the preceding render's gathers it keeps in <see cref="ViewsProbeHistory"/>, views shades the records into the lit image (<see cref="Parts.Lit"/>), the sky evaluates its field runs where the lit image's
    /// coverage is below one (<see cref="Parts.Sky"/>), and the composite writes the color (<see cref="Parts.Composite"/>).
    /// Every pass counts its kernels' work into the work counters (<see cref="RenderGraphFragmentPass.CountsKernelWork"/>):
    /// the raster passes each fragment they write to their target.</summary>
    public static RenderGraphPackageFragment NativeFragment { get; } = new(
        InputVersions: [],
        OutputVersions: [Color],
        Passes: [
            Raster(depth: Parts.MeshDepth, name: Parts.Mesh, target: Parts.MeshTarget),
            Pass(inputs: [Parts.MeshTarget], name: Parts.Pyramid, outputs: [Parts.MeshPyramid]),
            Pass(inputs: [Parts.MeshTarget, Parts.MeshPyramid], name: Parts.Surface, outputs: [Parts.Visibility, Parts.DrawThinning]),
            ProbeLookup,
            Pass(inputs: [Parts.Visibility, Parts.Probes, Parts.DrawThinning], name: Parts.Views, outputs: [Parts.Lit]),
            Pass(inputs: [Parts.Lit], name: Parts.Sky, outputs: SkyRuns) with { Members = SkyMembers },
            Pass(inputs: [Parts.Lit, Parts.Visibility, .. SkyRuns], name: Parts.Composite, outputs: [Color]) with { Members = SkyMembers },
        ],
        Resources: [
            Image(format: RenderGraphPackageCatalog.WorkingFormat, from: null, name: Parts.Lit, retained: true),
            .. SkyResources,
            Image(format: RenderGraphPackageCatalog.WorkingFormat, from: null, name: Color, retained: false),
            Image(format: MeshTargetFormat, from: null, name: Parts.MeshTarget, retained: true),
            // Two words a pyramid texel; the levels one up hold under a third of the extent's texels, with their tiles'
            // padding, and the kernels bound every level by the buffer's length.
            Buffer(
                count: [Term(1, ShaderPipelineCountBasis.Extent)],
                name: Parts.MeshPyramid,
                sizeBytes: null,
                strideBytes: sizeof(uint)
            ),
            new ShaderPipelineResource(
                Dimensions: ShaderPipelineDimensions.Relative(),
                Format: MeshDepthFormat.ToString(),
                ClearDepth: MeshClearDepth,
                Kind: ShaderPipelineResourceKind.Depth,
                Name: Parts.MeshDepth,
                Retained: true
            ),
            new ShaderPipelineResource(
                Count: [Term(1, ShaderPipelineCountBasis.Extent, ShaderPipelineCountBasis.Viewports)],
                Kind: ShaderPipelineResourceKind.Buffer,
                Name: Parts.Visibility,
                StrideBytes: VisibilityPixelByteLength,
                Retained: true
            ),
            Buffer(count: [Term(DrawThinningHeaderWords, ShaderPipelineCountBasis.Viewports), Term(1, ShaderPipelineCountBasis.MeshDrawMaskWords)],
                name: Parts.DrawThinning, sizeBytes: null, strideBytes: sizeof(uint)),
            ProbeRecords,
            ProbeHistory,
        ]
    );

    private static ShaderInterfaceMember Read(string name, ShaderValueType element) => ShaderInterfaceMember.ReadOnlyBuffer(
        element: element,
        group: ShaderInterfaceGroup.Pass,
        name: name
    );
    private static ShaderInterfaceMember Table(string name, ShaderValueType element) => ShaderInterfaceMember.ReadOnlyBuffer(
        element: element,
        group: ShaderInterfaceGroup.World,
        name: name
    );
    private static ShaderInterfaceMember Value(string name, ShaderValueType type) => ShaderInterfaceMember.Value(
        group: ShaderInterfaceGroup.Pass,
        name: name,
        type: type
    );
    private static ShaderInterfaceMember WorldImage(string name) => ShaderInterfaceMember.SampledImage(
        group: ShaderInterfaceGroup.World,
        name: name,
        type: ShaderValueType.Float4
    );
    private static ShaderInterfaceMember Written(string name, ShaderValueType element) => ShaderInterfaceMember.ReadWriteBuffer(
        element: element,
        group: ShaderInterfaceGroup.Pass,
        name: name
    );
    private static ShaderPipelineCountTerm Term(ulong elements, params ShaderPipelineCountBasis[] per) => new(
        Elements: elements,
        Per: per
    );
    // The count terms of a storage of `elements` a tile of the extent a pixel storage counts `pixels` over: each basis of
    // pixels as the basis of the tiles that hold them, and without the viewports basis where one storage serves every
    // viewport of the view.
    private static ShaderPipelineCountTerm[] PerTile(IReadOnlyList<ShaderPipelineCountTerm> pixels, ulong elements, bool perViewport = true) => [.. pixels.Select(selector: term => term with {
        Elements = elements,
        Per = [.. term.Per.Where(predicate: basis => (perViewport || (basis != ShaderPipelineCountBasis.Viewports))).Select(selector: static basis => basis switch {
            ShaderPipelineCountBasis.Extent => ShaderPipelineCountBasis.ExtentTiles,
            ShaderPipelineCountBasis.RenderExtent => ShaderPipelineCountBasis.RenderExtentTiles,
            _ => basis,
        })],
    })];
    private static ShaderPipelineResource Image(string name, GpuPixelFormat format, string? from, bool retained) => new(
        Dimensions: ShaderPipelineDimensions.Relative(),
        Format: format.ToString(),
        From: from,
        Name: name,
        Retained: retained
    );
    // A retained buffer counted by its bases, or of a fixed size.
    private static ShaderPipelineResource Buffer(string name, uint strideBytes, ulong? sizeBytes, IReadOnlyList<ShaderPipelineCountTerm>? count) => new(
        Count: count,
        Kind: ShaderPipelineResourceKind.Buffer,
        Name: name,
        SizeBytes: sizeBytes,
        StrideBytes: strideBytes,
        Retained: true
    );
    // A compute pass, whose kernel counts its own work as every pass of the fragment does.
    private static RenderGraphFragmentPass Pass(string name, string[] outputs, string[]? inputs = null) => new(
        CountsKernelWork: true,
        InputAccesses: [.. (inputs ?? []).Select(selector: static _ => RenderGraphPortAccess.ComputeRead)],
        Inputs: [.. (inputs ?? []).Select(selector: static input => new ResourceReference(Name: input))],
        Name: name,
        OutputAccesses: [.. outputs.Select(selector: static _ => RenderGraphPortAccess.ComputeWrite)],
        Outputs: [.. outputs.Select(selector: static output => new ResourceReference(Name: output))]
    );
    // A raster pass drawing the frame's mesh draws through the mesh pipeline into its target and depth.
    private static RenderGraphFragmentPass Raster(string name, string target, string depth) => new(
        CountsKernelWork: true,
        InputAccesses: [],
        Inputs: [],
        Name: name,
        OutputAccesses: [RenderGraphPortAccess.ColorAttachmentWrite, RenderGraphPortAccess.ColorAttachmentWrite],
        Outputs: [new ResourceReference(Name: target), new ResourceReference(Name: depth)]
    );

    /// <summary>The names of the fragment's passes and versions.</summary>
    public static partial class Parts {
        /// <summary>The mesh pass drawing the frame's mesh draws into the mesh visibility target.</summary>
        public const string Mesh = "mesh";
        /// <summary>The pyramid pass, writing the mesh depth pyramid the surface pass's occlusion reads from the mesh
        /// target.</summary>
        public const string Pyramid = "pyramid";
        /// <summary>The mesh depth pyramid (<see cref="SdfWorldPackage.MeshPyramid"/>).</summary>
        public const string MeshPyramid = "meshPyramid";
        /// <summary>The surface pass, writing every pixel's visibility record from the mesh target, the screen-space
        /// occlusion and the shadow cascades.</summary>
        public const string Surface = "surface";
        /// <summary>Shading the visibility records into the lit image.</summary>
        public const string Views = "views";
        /// <summary>The sky's field runs, evaluated where the lit image's coverage is below one.</summary>
        public const string Sky = "sky";
        /// <summary>The composite: the sky's runs in their authored order, the lit image over them by its coverage, then
        /// the fog and the bounded media, into the view's color.</summary>
        public const string Composite = "composite";
        /// <summary>The lit image: the hits' shaded color premultiplied by coverage and by the fog's transmittance over each
        /// hit's ray distance, the coverage in its alpha (one for a hit, zero on a miss), written by views in a native view
        /// and, at the output extent, by the resolve in a reduced or temporal one.</summary>
        public const string Lit = "lit";
        /// <summary>Each output pixel's surface transport, which the resolve writes for the composite in a reduced or
        /// temporal view, reconstructed from the render samples with the lit image's weights: two words a pixel
        /// (<c>shade/sdf-transport.hlsli</c>). With the first word's top bit clear, four half floats: the fog's in-scatter
        /// weight and the coverage over the ray distance, scaled, in the first word, the haze's and the medium's
        /// in-scatter weights in the second; with it set, a pixel the resolve copied whole from one render sample, carrying
        /// that sample's ray distance's float bits, from which the composite derives the transport as a native view's
        /// composite does.</summary>
        public const string Transport = "transport";
        /// <summary>The sky's lowest field run, which composes over nothing, so its offset alone, with whether the sky
        /// evaluated the texel in its alpha.</summary>
        public const string SkyBase = "skyBase";
        /// <summary>The first of the sky's upper field runs' images: six half floats a run (its scale, then its offset),
        /// packed across the upper images' channels in run order.</summary>
        public const string SkyUpper0 = "skyUpper0";
        /// <summary>The second of the sky's upper field runs' images.</summary>
        public const string SkyUpper1 = "skyUpper1";
        /// <summary>The third of the sky's upper field runs' images.</summary>
        public const string SkyUpper2 = "skyUpper2";
        /// <summary>The mesh visibility target.</summary>
        public const string MeshTarget = "meshTarget";
        /// <summary>The mesh pass's depth attachment.</summary>
        public const string MeshDepth = "meshDepth";
        /// <summary>The surface pass's compact table of draws whose thinning changed in this view.</summary>
        public const string DrawThinning = "drawThinning";
        /// <summary>The visibility records the surface pass writes.</summary>
        public const string Visibility = "visibility";
        /// <summary>The reactivity buffer views writes where it shades and the resolve reads.</summary>
        public const string Reactivity = "reactivity";
        /// <summary>The render samples' air views writes where it shades and the resolve reads
        /// (<see cref="SdfWorldPackage.SampleAir"/>).</summary>
        public const string SampleAir = "sampleAir";
        /// <summary>The history color: the resolved color, one image a frame slot, read by the next frame.</summary>
        public const string HistoryColor = "historyColor";
        /// <summary>The history surface: each output pixel's identity, ray distance, gathered weight and accumulated
        /// transport, read by the next frame.</summary>
        public const string HistorySurface = "historySurface";
        /// <summary>The stationary window: each output pixel's phase mask and per-phase samples, one retained allocation
        /// the resolve updates in place (<see cref="SdfWorldPackage.HistoryWindowWritten"/>).</summary>
        public const string HistoryWindow = "historyWindow";
        /// <summary>The stationary window of the footprints that show glass, pooled by output tile, which a temporal resolve
        /// with glass updates in place (<see cref="SdfWorldPackage.GlassWindowWritten"/>).</summary>
        public const string GlassWindow = "glassWindow";
    }
}
