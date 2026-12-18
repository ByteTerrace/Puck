using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Cameras;
using Puck.Maths;
using Puck.Shaders;
using static Puck.Shaders.ShaderParameterWriter;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>The values a pass block takes from the tables that packed its frame (<see cref="SdfWorldTables.PassValues"/>).</summary>
/// <param name="ScreenCount">One past the highest screen whose source is bound, or zero when none is.</param>
/// <param name="InstanceMaskWordCount">The live program's instance-mask width, which a bake lattice's mask uses.</param>
/// <param name="MeshDraws">The frame's mesh draws.</param>
/// <param name="DebugMode">The debug view mode; zero renders the final image.</param>
/// <param name="Exposures">The views' exposures, or <see langword="null"/> to expose every view by one.</param>
/// <param name="ShadeDefaultFirst">The default program's first vector in the appearance allocation.</param>
/// <param name="DebugOptions">What the debug view reads beside its mode.</param>
/// <param name="Field">The field views the field pass and the composite read, all zero for none.</param>
/// <param name="Lights">The lights the tables packed (<see cref="SdfWorldTables.Lights"/>: the frame's lights and its
/// screens' face lights), or <see langword="null"/> for the frame's own.</param>
/// <param name="ShadeDefaultReady">The readiness bits of the default program's published straight-line permutation
/// (<see cref="SdfShadeKernels.ReadyOf"/>), zero for none.</param>
/// <param name="FrameLightCount">The count of the frame's own lights before face lights, or <see langword="null"/> for <c>frame.Lights.Count</c>.</param>
/// <param name="PosedVertices">The vertices one pose set of the posed vertices holds (<see cref="SdfWorldTables.PosedVertices"/>),
/// which a view's set starts at that many times its set (<see cref="SdfPoseOverlay.SetOf"/>).</param>
/// <param name="ShadeViews">The first vector of the binding table each view of the frame wears, by view, zero for a view
/// that wears its materials' own (<see cref="SdfViewShade"/>), or <see langword="null"/> for none; a new list whenever the
/// tables repack it.</param>
/// <param name="ShadeGlosses">The first vector of the gloss table each view of the frame reads (<see cref="SdfShadeGlossTable"/>),
/// by view, zero for a view that reads its materials' rows, or <see langword="null"/> for none; a new list whenever the
/// tables repack it.</param>
/// <param name="MeshEntries">The look entries the bound entry region holds, the bound every look-entry word read holds its
/// entry to.</param>
public readonly record struct SdfPassValues(uint ScreenCount, uint InstanceMaskWordCount, uint MeshDraws, int DebugMode, SdfViewExposures? Exposures = null, uint ShadeDefaultFirst = 0, DebugViewOptions DebugOptions = default, SdfFieldValues Field = default, SdfLights? Lights = null, uint ShadeDefaultReady = 0u, uint? FrameLightCount = null, uint PosedVertices = 0, IReadOnlyList<uint>? ShadeViews = null, IReadOnlyList<uint>? ShadeGlosses = null, uint MeshEntries = 0u) {
    internal float ResidentReach { get; init; }

    /// <summary>Distance to opaque haze over missing first floors, in metres. Null once coverage stands.</summary>
    public float? LandingReach { get; init; }

    /// <summary>Returns the first vector of the binding table a view wears (<c>SdfWorldPackage.ShadeView</c>).</summary>
    /// <param name="view">The view's index in the frame.</param>
    /// <returns>The vector, or zero for a view that wears its materials' own.</returns>
    public uint ShadeViewOf(int view) => (((ShadeViews is { } views) && (((uint)view) < ((uint)views.Count))) ? views[view] : 0u);
    /// <summary>Returns the first vector of the gloss table a view reads (<c>SdfWorldPackage.ShadeGloss</c>).</summary>
    /// <param name="view">The view's index in the frame.</param>
    /// <returns>The vector, or zero for a view that reads its materials' rows.</returns>
    public uint ShadeGlossOf(int view) => (((ShadeGlosses is { } glosses) && (((uint)view) < ((uint)glosses.Count))) ? glosses[view] : 0u);
}
/// <summary>
/// Writes what one view's passes read of a frame into an <c>sdf.world</c> pass block: the world values, the view's camera,
/// the frame's levers, its light count and shadow slots, and its curvature shading, each at the offset the generated
/// declarations read it from (<see cref="SdfWorldInterfaces.WorldParameters"/>). It is the one writer of that block; the
/// kernels read each value by name through <c>isa/sdf-world.interface.hlsli</c>. The lights and the sky are no part of
/// it: the tables write them into their own regions (<see cref="SdfLights.Pack"/>, <see cref="SdfSky.Pack"/>).
/// </summary>
public static partial class SdfFrameBlock {
    internal static float ExposureOf(SdfFrame frame, int view, SdfViewExposures? exposures) =>
        ((frame.ViewAt(index: view).FarOverlay is null) ? (exposures?.MultiplierOf(view: view) ?? 1f) : frame.Exposure.GainAt(ev100: frame.Exposure.Ev100));

    private static readonly ShaderPipelineParameterLayout Layout = SdfWorldInterfaces.WorldParameters;
    private static readonly int AspectRatio = Offset(member: SdfWorldPackage.AspectRatio);
    private static readonly int CurvatureCavity = Offset(member: SdfWorldPackage.CurvatureCavity);
    private static readonly int CurvatureInk = Offset(member: SdfWorldPackage.CurvatureInk);
    private static readonly int CurvatureInkColor = Offset(member: SdfWorldPackage.CurvatureInkColor);
    private static readonly int CurvatureInkHigh = Offset(member: SdfWorldPackage.CurvatureInkHigh);
    private static readonly int CurvatureInkLow = Offset(member: SdfWorldPackage.CurvatureInkLow);
    private static readonly int CurvatureRim = Offset(member: SdfWorldPackage.CurvatureRim);
    private static readonly int DebugMode = Offset(member: SdfWorldPackage.DebugMode);
    private static readonly int DebugOptions = Offset(member: SdfWorldPackage.DebugOptions);
    private static readonly int DisableAmbientOcclusion = Offset(member: SdfWorldPackage.DisableAmbientOcclusion);
    private static readonly int AmbientObscurance = Offset(member: SdfWorldPackage.AmbientObscurance);
    private static readonly int SurfaceQuality = Offset(member: SdfWorldPackage.SurfaceQuality);
    private static readonly int GlassSurfaceQuality = ((int)SdfWorldInterfaces.GlassParameters.BlockOffsetOf(member: SdfWorldPackage.SurfaceQuality));

    private const uint GlassSingleShadeBit = 0x10000u;

    private static readonly int ScreenStandby = Offset(member: SdfWorldPackage.ScreenStandby);
    private static readonly int GeometryOnly = Offset(member: SdfWorldPackage.GeometryOnly);
    private static readonly int ScreenFidelity = Offset(member: SdfWorldPackage.ScreenFidelity);
    private static readonly int ScreenReflections = Offset(member: SdfWorldPackage.ScreenReflections);
    private static readonly int ReflectionLeast = Offset(member: SdfWorldPackage.ReflectionLeast);
    private static readonly int ScreenWindows = Offset(member: SdfWorldPackage.ScreenWindows);
    private static readonly int DisableSoftShadows = Offset(member: SdfWorldPackage.DisableSoftShadows);
    private static readonly int FarDistance = Offset(member: SdfWorldPackage.FarDistance);
    private static readonly int FrustumOffset = Offset(member: SdfWorldPackage.FrustumOffset);
    private static readonly int GridCursor = Offset(member: SdfWorldPackage.GridCursor);
    private static readonly int GridCursorColor = Offset(member: SdfWorldPackage.GridCursorColor);
    private static readonly int GridMark = Offset(member: SdfWorldPackage.GridMark);
    private static readonly int GridMarkColor = Offset(member: SdfWorldPackage.GridMarkColor);
    private static readonly int GridFlags = Offset(member: SdfWorldPackage.GridFlags);
    private static readonly int GridMajorEvery = Offset(member: SdfWorldPackage.GridMajorEvery);
    private static readonly int GridObjectColor = Offset(member: SdfWorldPackage.GridObjectColor);
    private static readonly int GridReach = Offset(member: SdfWorldPackage.GridReach);
    private static readonly int GridWorldColor = Offset(member: SdfWorldPackage.GridWorldColor);
    private static readonly int GridLineWidth = Offset(member: SdfWorldPackage.GridLineWidth);
    private static readonly int GridObjectFrame = Offset(member: SdfWorldPackage.GridObjectFrame);
    private static readonly int GridObjectOrigin = Offset(member: SdfWorldPackage.GridObjectOrigin);
    private static readonly int GridObjectPatchRadius = Offset(member: SdfWorldPackage.GridObjectPatchRadius);
    private static readonly int FieldPlane = Offset(member: SdfWorldPackage.FieldPlane);
    private static readonly int FieldStyle = Offset(member: SdfWorldPackage.FieldStyle);
    private static readonly int FieldScope = Offset(member: SdfWorldPackage.FieldScope);
    private static readonly int GridObjectPitch = Offset(member: SdfWorldPackage.GridObjectPitch);
    private static readonly int GridPlaneY = Offset(member: SdfWorldPackage.GridPlaneY);
    private static readonly int GridWorldFrame = Offset(member: SdfWorldPackage.GridWorldFrame);
    private static readonly int GridWorldOrigin = Offset(member: SdfWorldPackage.GridWorldOrigin);
    private static readonly int GridWorldPitch = Offset(member: SdfWorldPackage.GridWorldPitch);
    private static readonly int PreviousView = Offset(member: SdfWorldPackage.PreviousView);
    private static readonly int PreviousFlowLanes = Offset(member: SdfWorldPackage.PreviousFlowLanes);
    private static readonly int DrawThinningFrame = Offset(member: SdfWorldPackage.DrawThinningFrame);
    private static readonly int Jitter = Offset(member: SdfWorldPackage.Jitter);

    internal static readonly int ViewsRate = Offset(member: SdfWorldPackage.ViewsRate);

    private static readonly int HistoryFrames = Offset(member: SdfWorldPackage.HistoryFrames);
    private static readonly int Temporal = Offset(member: SdfWorldPackage.Temporal);
    private static readonly int TemporalMoved = Offset(member: SdfWorldPackage.TemporalMoved);
    private static readonly int ImageExtent = Offset(member: SdfWorldPackage.ImageExtent);
    private static readonly int LightCount = Offset(member: SdfWorldPackage.LightCount);
    private static readonly int FrameLightCount = Offset(member: SdfWorldPackage.FrameLightCount);
    private static readonly int OccluderCount = Offset(member: SdfWorldPackage.OccluderCount);
    private static readonly int OccluderMask = Offset(member: SdfWorldPackage.OccluderMask);
    private static readonly int DirectionalLightMask = Offset(member: SdfWorldPackage.DirectionalLightMask);
    private static readonly int RangedLightMask = Offset(member: SdfWorldPackage.RangedLightMask);
    private static readonly int ViewBlendLights = Offset(member: SdfWorldPackage.ViewBlendLights);
    private static readonly int ViewLightShares = Offset(member: SdfWorldPackage.ViewLightShares);
    private static readonly int Exposure = Offset(member: SdfWorldPackage.Exposure);
    private static readonly int LightScale = Offset(member: SdfWorldPackage.LightScale);
    private static readonly int StyleMode = Offset(member: SdfWorldPackage.StyleMode);
    private static readonly int DisplayPixels = Offset(member: SdfWorldPackage.DisplayPixels);
    private static readonly int InkEdges = Offset(member: SdfWorldPackage.InkEdges);
    private static readonly int ExposeShare = Offset(member: SdfWorldPackage.ExposeShare);
    private static readonly int AirLight = Offset(member: SdfWorldPackage.AirLight);
    private static readonly int MeterLuminance = Offset(member: SdfWorldPackage.MeterLuminance);
    private static readonly int MeterLight = Offset(member: SdfWorldPackage.MeterLight);
    private static readonly int LocalAdaptation = Offset(member: SdfWorldPackage.LocalAdaptation);
    private static readonly int LocalReflectance = Offset(member: SdfWorldPackage.LocalReflectance);
    private static readonly int LocalAdaptationRange = Offset(member: SdfWorldPackage.LocalAdaptationRange);
    private static readonly int SkyPeakLuminance = Offset(member: SdfWorldPackage.SkyPeakLuminance);
    private static readonly int FlowClock = Offset(member: SdfWorldPackage.FlowClock);
    private static readonly int WorldLanes = Offset(member: SdfWorldPackage.WorldLanes);
    private static readonly int MeshDraws = Offset(member: SdfWorldPackage.MeshDraws);
    private static readonly int MeshEntries = Offset(member: SdfWorldPackage.MeshEntryCount);
    private static readonly int NearDistance = Offset(member: SdfWorldPackage.NearDistance);
    private static readonly int ViewClip = Offset(member: SdfWorldPackage.ViewClip);
    private static readonly int ShadeView = Offset(member: SdfWorldPackage.ShadeView);
    private static readonly int ShadeGloss = Offset(member: SdfWorldPackage.ShadeGloss);
    private static readonly int HistoryTrail = Offset(member: SdfWorldPackage.HistoryTrail);
    private static readonly int ScreenCount = Offset(member: SdfWorldPackage.ScreenCount);
    private static readonly int StampFade = Offset(member: SdfWorldPackage.StampFade);
    private static readonly int Preview = Offset(member: SdfWorldPackage.Preview);
    private static readonly int PreviewTint = Offset(member: SdfWorldPackage.PreviewTint);
    private static readonly int PoseOverlay = Offset(member: SdfWorldPackage.PoseOverlay);
    private static readonly int ShadowSlots = Offset(member: SdfWorldPackage.ShadowSlots);
    private static readonly int ShadowSlotCount = Offset(member: SdfWorldPackage.ShadowSlotCount);
    private static readonly int ShadowRoles = Offset(member: SdfWorldPackage.ShadowRoles);
    private static readonly int ShadowFadeCount = Offset(member: SdfWorldPackage.ShadowFadeCount);
    private static readonly int TanHalfFieldOfView = Offset(member: SdfWorldPackage.TanHalfFieldOfView);
    private static readonly int ViewBase = Offset(member: SdfWorldPackage.ViewBase);
    private static readonly int ViewForward = Offset(member: SdfWorldPackage.ViewForward);
    private static readonly int ViewPosition = Offset(member: SdfWorldPackage.ViewPosition);
    private static readonly int ThinViewer = Offset(member: SdfWorldPackage.ThinViewer);
    private static readonly int ViewRight = Offset(member: SdfWorldPackage.ViewRight);
    private static readonly int ViewUp = Offset(member: SdfWorldPackage.ViewUp);
    private static readonly int ViewportCount = Offset(member: SdfWorldPackage.ViewportCount);
    private static readonly int WorkCounterRow = Offset(member: ShaderWorkCounters.Row);
    private static readonly int WorkCounterDetailRow = Offset(member: ShaderWorkCounters.DetailRow);

    /// <summary>Gets the bytes of the pass block, a multiple of 16.</summary>
    public static int SizeBytes => ((int)Layout.SizeBytes);

    // One common frame value's bytes in this block and in another pass layout.
    internal readonly record struct Copy(int Source, int Destination, int Length);

    // Where the common frame values (SdfWorldPackage.Values) lie in another pass layout, by name: compiled once per layout,
    // since layout-only values may shift common members.
    internal static Copy[] CopiesInto(ShaderPipelineParameterLayout layout) => [.. SdfWorldPackage.Values.Select(selector: member => new Copy(
        Source: Offset(member: member.Name),
        Destination: ((int)layout.BlockOffsetOf(member: member.Name)),
        Length: checked((int)(member.Type!.Value.SizeBytes() * (member.Length ?? 1)))))];
    // Writes a view's common frame values into a pass block of another layout: the frame, the residency's irradiance volume,
    // the view's cascade set, the instance's temporal sample and the preceding view, laid out by this one writer and copied
    // by name, so every pass reads them as the world passes do.
    internal static void WriteInto(Span<byte> passBlock, ReadOnlySpan<Copy> copies, in SdfPassValues tables, SdfFrame frame, int view,
        uint width, uint height, SdfTemporalHistory temporal, bool temporalEnabled, SdfWorldResidency residency, in SdfMeshShadowCascades cascades,
        ulong drawThinningFrame, SdfViewLights? selection = null) {
        Span<byte> block = stackalloc byte[SizeBytes];

        block.Clear();
        Write(block: block, frame: frame, height: height, selection: selection, tables: tables, view: view, width: width);
        WriteSceneLighting(block, frame.ViewAt(index: view), residency.MeshIrradianceParameters, in cascades);
        WriteTemporal(block: block, jitter: temporal.Jitter, historyFrames: temporal.Frames, temporal: temporalEnabled, period: temporal.Period, moved: temporal.Moving, trail: temporal.TrailOf(trail: frame.ViewAt(index: view).Trail));
        WritePreviousView(block: block, view: temporal.PreviousView, valid: temporal.HasPreviousView);
        WriteDrawThinningFrame(block: block, frame: drawThinningFrame);
        foreach (var copy in copies) {
            block.Slice(length: copy.Length, start: copy.Source).CopyTo(destination: passBlock.Slice(length: copy.Length, start: copy.Destination));
        }
    }
    internal static void WriteDrawThinningFrame(Span<byte> block, ulong frame) {
        WriteUInt32(block: block, offset: DrawThinningFrame, value: unchecked((uint)frame));
        WriteUInt32(block: block, offset: (DrawThinningFrame + sizeof(uint)), value: ((uint)(frame >> 32)));
    }
    // Sets or clears the single-specialized-program flag in a glass shading pass block's `surfaceQuality.z` word.
    internal static void SetGlassSingleShade(Span<byte> passBlock, bool singleShade) {
        var offset = (GlassSurfaceQuality + (2 * sizeof(uint)));
        var word = MemoryMarshal.Read<uint>(source: passBlock.Slice(length: sizeof(uint), start: offset));

        WriteUInt32(block: passBlock, offset: offset, value: (singleShade ? word | GlassSingleShadeBit : word & ~GlassSingleShadeBit));
    }

    /// <summary>Writes the instance's temporal sample after the frame values, keeping cadence signatures independent of jitter.</summary>
    /// <param name="block">The pass block.</param>
    /// <param name="jitter">The ray offset in render pixels.</param>
    /// <param name="historyFrames">The number of preceding samples in the current epoch.</param>
    /// <param name="temporal">Whether the view runs the temporal fragment (<see cref="SdfWorldPackage.TemporalFragment"/>).</param>
    /// <param name="moved">Whether the view settles from a change that moved only draws it shows
    /// (<see cref="SdfTemporalHistory.Moving"/>).</param>
    /// <param name="trail">The view's trail for this render (<see cref="SdfTemporalHistory.TrailOf"/>), zero for none;
    /// a view that resolves no history keeps none.</param>
    /// <param name="period">The live grid's jitter cycle and saturation weight.</param>
    public static void WriteTemporal(Span<byte> block, Vector2 jitter, uint historyFrames, bool temporal, bool moved = false, Vector2 trail = default, uint period = SdfWorldPackage.NativeTemporalPeriod) {
        WriteSingle(block: block, offset: Jitter, value: jitter.X);
        WriteSingle(block: block, offset: (Jitter + sizeof(float)), value: jitter.Y);
        WriteUInt32(block: block, offset: HistoryFrames, value: historyFrames);
        WriteUInt32(block: block, offset: Temporal, value: (temporal ? period : 0u));
        WriteUInt32(block: block, offset: TemporalMoved, value: ((temporal && moved) ? 1u : 0u));
        WriteSingle(block: block, offset: HistoryTrail, value: (temporal ? trail.X : 0f));
        WriteSingle(block: block, offset: (HistoryTrail + sizeof(float)), value: (temporal ? trail.Y : 0f));
    }
    /// <summary>Writes the preceding render's camera, lens and jitter for visibility reprojection: position and
    /// validity, right and tangent, up and aspect, forward, the render extent and the jitter in render pixels, then the
    /// near distance and the unjittered frustum offset (<c>frame/sdf-reprojection.hlsli</c>).</summary>
    /// <param name="block">The pass block.</param>
    /// <param name="view">The preceding view and sample grid.</param>
    /// <param name="valid">Whether the preceding render belongs to this epoch.</param>
    public static void WritePreviousView(Span<byte> block, SdfReprojectionView view, bool valid) {
        var rows = MemoryMarshal.Cast<byte, float>(span: block.Slice(length: (24 * sizeof(float)), start: PreviousView));

        rows.Clear();
        WriteVector4(block: block, offset: PreviousFlowLanes, value: (valid ? view.FlowLanes : default));
        if (!valid) {
            return;
        }
        var camera = view.Camera;

        rows[0] = camera.Position.X; rows[1] = camera.Position.Y; rows[2] = camera.Position.Z; rows[3] = 1f;
        rows[4] = camera.Right.X; rows[5] = camera.Right.Y; rows[6] = camera.Right.Z; rows[7] = camera.TanHalfFieldOfView;
        rows[8] = camera.Up.X; rows[9] = camera.Up.Y; rows[10] = camera.Up.Z; rows[11] = camera.AspectRatio;
        rows[12] = camera.Forward.X; rows[13] = camera.Forward.Y; rows[14] = camera.Forward.Z; rows[15] = view.FlowClock;
        rows[16] = view.Width; rows[17] = view.Height; rows[18] = view.Jitter.X; rows[19] = view.Jitter.Y;
        rows[20] = camera.Near;
        rows[21] = camera.FrustumOffset.X;
        rows[22] = camera.FrustumOffset.Y;
    }
    /// <summary>Writes the cell edge of the reflection records the pass reads or writes
    /// (<see cref="SdfWorldPackage.ScreenReflections"/>) and the least share a reflection returns for its ray to be traced
    /// (<see cref="SdfWorldPackage.ReflectionLeast"/>), which <see cref="Write"/> leaves alone: the edge follows the pass's
    /// fragment, never what the view renders from, so a view's signature never reads it, and the reflection pass's own
    /// signature folds the share (<see cref="SdfWorldTables.PassSignature(SdfFrame, int, string, long, long)"/>).</summary>
    /// <param name="block">The pass block, at least <see cref="SizeBytes"/> bytes.</param>
    /// <param name="cell">The records' cell edge in render pixels, as the fragment allocated them
    /// (<see cref="SdfWorldPackage.ReflectionCellOf"/>), or zero for a pass whose fragment hands it none.</param>
    /// <param name="least">The least share (<see cref="ReflectionLeastOf"/>).</param>
    public static void WriteScreenReflections(Span<byte> block, uint cell, float least) {
        WriteUInt32(block: block, offset: ScreenReflections, value: cell);
        WriteSingle(block: block, offset: ReflectionLeast, value: least);
    }
    /// <summary>Returns the least share of arriving light a surface's reflection of the screen returns for its mirror ray
    /// to be traced under a frame's settings: the tolerance's (<see cref="SdfTolerance.ReflectionLeast"/>) where the
    /// device traces reflections, and otherwise two, a share no surface returns.</summary>
    /// <param name="settings">The frame's settings.</param>
    /// <param name="traces">Whether the pass has what a trace reads; <see langword="false"/> traces nothing.</param>
    /// <returns>The least share.</returns>
    public static float ReflectionLeastOf(in SdfFrameSettings settings, bool traces = true) =>
        ((traces && settings.Reflections) ? settings.Tolerance.ReflectionLeast : 2f);
    /// <summary>Writes the pass's row of the work counters into its pass block (<see cref="ShaderWorkCounters.Row"/>),
    /// which <see cref="Write"/> leaves alone: the row names the pass, never what the view renders from, so a view's
    /// signature never reads it.</summary>
    /// <param name="block">The pass block, at least <see cref="SizeBytes"/> bytes.</param>
    /// <param name="row">The pass's row.</param>
    public static void WriteWorkCounterRow(Span<byte> block, uint row) =>
        WriteUInt32(block: block, offset: WorkCounterRow, value: row);
    /// <summary>Writes the mesh counts a block bounds its draw and look-entry words by, which <see cref="Write"/> writes
    /// for a view and a table pass block carries alone (SdfWorldTables.WriteTablePassBlock).</summary>
    /// <param name="block">The pass block, at least <see cref="SizeBytes"/> bytes.</param>
    /// <param name="meshDraws">The staged draws.</param>
    /// <param name="meshEntries">The staged look entries the bound entry region holds.</param>
    public static void WriteMeshCounts(Span<byte> block, uint meshDraws, uint meshEntries) {
        WriteUInt32(block: block, offset: MeshDraws, value: meshDraws);
        WriteUInt32(block: block, offset: MeshEntries, value: meshEntries);
    }
    /// <summary>Writes the first named detail row. Zero disables named detail counting.</summary>
    /// <param name="block">The pass block.</param>
    /// <param name="row">The first named detail row.</param>
    public static void WriteWorkCounterDetailRow(Span<byte> block, uint row) =>
        WriteUInt32(block: block, offset: WorkCounterDetailRow, value: row);
    /// <summary>Writes the part of each screen's glass its source's image spans (<see cref="SdfWorldPackage.ScreenWindows"/>),
    /// which <see cref="Write"/> leaves alone: the windows follow the images the pass samples, whose publications its
    /// signature folds already (<see cref="SdfWorldPasses"/>).</summary>
    /// <param name="block">The pass block, at least <see cref="SizeBytes"/> bytes.</param>
    /// <param name="windows">One window a screen, by screen index; at most <see cref="SdfWorldPackage.ScreenSourceCount"/>.</param>
    public static void WriteScreenWindows(Span<byte> block, ReadOnlySpan<Vector4> windows) {
        for (var screen = 0; (screen < Math.Min(val1: windows.Length, val2: SdfWorldPackage.ScreenSourceCount)); screen++) {
            WriteVector4(block: block, offset: (ScreenWindows + (screen * 16)), value: windows[screen]);
        }
    }
    /// <summary>Returns the forward distance of the plane a perspective view's surfaces are rendered from: the larger of
    /// <see cref="CameraSnapshot.Near"/> and <see cref="SdfWorldPackage.MinimumNear"/>. The mesh pass clips there
    /// (<see cref="ViewProjection.Create"/>'s <c>near</c>). The pass block carries the camera's own near distance, which
    /// the bounded volumes start from, and perspective kernels apply this floor themselves. The scoped orthographic
    /// light camera uses its finite projection's positive near plane directly.</summary>
    /// <param name="camera">The view's camera.</param>
    /// <returns>The plane's forward distance, in world units; at least <see cref="SdfWorldPackage.MinimumNear"/>.</returns>
    public static float NearOf(in CameraSnapshot camera) =>
        MathF.Max(
            x: camera.Near,
            y: SdfWorldPackage.MinimumNear
        );
    /// <summary>Writes a view's values into a pass block: its render extent, the frame's bound screens and mesh draws the
    /// tables packed, the view's camera and quality
    /// (<see cref="SdfViewSnapshot.Quality"/>), the far distance and the debug view mode, the frame's bench levers, its
    /// light count and shadow slots (<see cref="SdfLights"/>), its analytic occluders' count (<see cref="SdfOccluders"/>),
    /// the view's selection of both (<see cref="SdfViewLights"/>), and its curvature shading. The extent is not written:
    /// the node writes it.</summary>
    /// <param name="block">The pass block, at least <see cref="SizeBytes"/> bytes.</param>
    /// <param name="tables">The values of the tables that packed <paramref name="frame"/>.</param>
    /// <param name="frame">The frame.</param>
    /// <param name="view">The view's index in <see cref="SdfFrame.Views"/>.</param>
    /// <param name="width">The view's render width, in pixels.</param>
    /// <param name="height">The view's render height, in pixels.</param>
    /// <param name="selection">The view's selection of lights and occluders, chosen once a frame by the tables
    /// (<see cref="SdfWorldTables.ViewLightsOf"/>), or <see langword="null"/> to select from <paramref name="frame"/>
    /// directly (<see cref="SdfLightSelection.SelectView"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> is <see langword="null"/>.</exception>
    public static void Write(Span<byte> block, in SdfPassValues tables, SdfFrame frame, int view, uint width, uint height, SdfViewLights? selection = null) {
        ArgumentNullException.ThrowIfNull(argument: frame);
        SdfCadenceWork.ProcessWork.Count(kind: SdfCadenceWork.Blocks);

        WriteTemporal(block: block, jitter: Vector2.Zero, historyFrames: 0, temporal: false);
        WritePreviousView(block: block, valid: false, view: default);

        ref readonly var snapshot = ref frame.ViewAt(index: view);
        var camera = snapshot.Camera;
        var far = snapshot.FarDistanceOf(sceneDistance: frame.FarDistance);
        var haze = 0f;

        if ((snapshot.FarOverlay is null) && (tables.ResidentReach > 0f) && (tables.ResidentReach < far)) {
            far = tables.ResidentReach;
            haze = MathF.Max(x: frame.Settings.InteractionReach, y: (0.8f * far));
        }
        // Positive W fades surfaces at the granted horizon. Negative W covers all layers,
        // including a ray that would otherwise see sky through a missing first floor.
        if (tables.LandingReach is { } landing) { haze = -MathF.Max(x: 0.0001f, y: MathF.Min(x: landing, y: far)); }
        var quality = snapshot.Quality;
        var rate = (frame.Settings.ViewsRate ?? SdfViewsRate.Full);

        WriteUInt32(block: block, offset: ViewsRate, value: ((uint)rate.Interval));
        block.Slice(length: (3 * sizeof(uint)), start: (ViewsRate + sizeof(uint))).Clear();
        // A phase contributes one period's reciprocal to the window, which is the change a view that holds no tile
        // restarts at. Only a view that holds tiles sets its own bounds; any other carries no pixel. A view that holds
        // weighs a change of light in the display's levels, through the curve the display pass applies.
        var holds = (rate.Interval > 1);
        var tone = frame.Tone;

        WriteVector4(block: block, offset: Offset(member: SdfWorldPackage.ViewsRateBounds),
            value: new Vector4((holds ? frame.Settings.Tolerance.Value : 0f), (holds ? rate.Detail : 0f), (holds ? rate.Lobe : 0f),
                (holds ? rate.LightChange : (1f / SdfWorldPackage.TemporalPeriod(renderScale: snapshot.RenderGrid)))));
        WriteVector4(block: block, offset: Offset(member: SdfWorldPackage.ViewsRateTone),
            value: new Vector4(tone.Peak, tone.Contrast, tone.LinearStart, tone.LinearLength));
        WriteSingle(block: block, offset: Offset(member: SdfWorldPackage.ViewsRateToe), value: tone.Toe);

        WriteUInt32(block: block, offset: ImageExtent, value: width);
        WriteUInt32(block: block, offset: (ImageExtent + sizeof(uint)), value: height);
        WriteUInt32(block: block, offset: ViewportCount, value: 1u);
        WriteUInt32(block: block, offset: ViewBase, value: 0u);
        WriteUInt32(block: block, offset: ScreenCount, value: ((snapshot.FarOverlay is null) ? tables.ScreenCount : 0u));
        WriteUInt32(block: block, offset: MeshDraws, value: tables.MeshDraws);
        WriteUInt32(block: block, offset: MeshEntries, value: tables.MeshEntries);
        WriteVector3(block: block, offset: ViewPosition, value: camera.Position);
        WriteVector4(block: block, offset: ThinViewer, value: new Vector4(value: camera.Position, w: 1f));
        WriteVector3(block: block, offset: ViewRight, value: camera.Right);
        WriteVector3(block: block, offset: ViewUp, value: camera.Up);
        WriteVector3(block: block, offset: ViewForward, value: camera.Forward);
        WriteSingle(block: block, offset: TanHalfFieldOfView, value: camera.TanHalfFieldOfView);
        WriteSingle(block: block, offset: AspectRatio, value: camera.AspectRatio);
        WriteSingle(block: block, offset: FrustumOffset, value: camera.FrustumOffset.X);
        WriteSingle(block: block, offset: (FrustumOffset + sizeof(float)), value: camera.FrustumOffset.Y);
        WriteSingle(block: block, offset: NearDistance, value: camera.Near);
        WriteVector4(block: block, offset: ViewClip, value: ((snapshot.Clip.Depth > 0f)
            ? new Vector4(x: snapshot.Clip.Depth, y: MathF.Max(x: 0f, y: snapshot.Clip.Radius), z: snapshot.Clip.Spread, w: haze)
            : new Vector4(w: haze, x: 0f, y: 0f, z: 0f)));
        WriteSingle(block: block, offset: FarDistance, value: far);
        WriteUInt32(block: block, offset: DebugMode, value: ((uint)tables.DebugMode));
        WriteVector4(block: block, offset: DebugOptions, value: new Vector4(x: tables.DebugOptions.Tolerance, y: (tables.DebugOptions.Bodies ? 1f : 0f), z: tables.DebugOptions.Band, w: 0f));
        WriteIndirectControls(block: block, frame: frame);
        // Face lights follow the frame's lights in the table. A product sees its world's own light records only.
        var product = (snapshot.FarOverlay is not null);
        var lights = (product ? frame.Lights : (tables.Lights ?? frame.Lights));
        var curvature = lights.Curvature;

        WriteUInt32(block: block, offset: LightCount, value: ((uint)lights.Count));
        WriteUInt32(block: block, offset: FrameLightCount, value: (product ? (uint)lights.Count : (tables.FrameLightCount ?? ((uint)frame.Lights.Count))));

        var occluders = frame.Occluders;
        SdfViewLights shaded;

        if (selection is { } given) {
            shaded = given;
        } else {
            int[] selected = [];

            SdfCadenceWork.ProcessWork.Count(kind: SdfCadenceWork.LightSelections);
            shaded = SdfLightSelection.SelectView(camera: in camera, count: out _, exposure: ExposureOf(frame, view, tables.Exposures), far: far, lights: lights, occluders: occluders, selected: ref selected);
        }

        WriteUInt32(block: block, offset: OccluderCount, value: ((uint)occluders.Count));
        WriteUInt32(block: block, offset: ViewBlendLights, value: unchecked((uint)shaded.SharedLights));
        WriteUInt32(block: block, offset: (ViewBlendLights + sizeof(uint)), value: ((uint)(shaded.SharedLights >> 32)));
        WriteUInt32(block: block, offset: ViewLightShares, value: shaded.SharedMask);
        for (var word = 0; (word < 4); word++) {
            WriteUInt32(block: block, offset: (OccluderMask + (word * sizeof(uint))), value: BitWords.Word32(mask: shaded.Occluders, word: word));
            WriteUInt32(block: block, offset: (DirectionalLightMask + (word * sizeof(uint))), value: BitWords.Word32(mask: shaded.Directional, word: word));
            WriteUInt32(block: block, offset: (RangedLightMask + (word * sizeof(uint))), value: BitWords.Word32(mask: shaded.Ranged, word: word));
        }
        var gain = ExposureOf(frame, view, tables.Exposures);

        WriteSingle(block: block, offset: Exposure, value: gain);
        WriteSingle(block: block, offset: LightScale, value: (product ? SdfPhotometry.StoredLightScale(held: 0f, multiplier: gain) : (tables.Exposures?.LightScaleOf(view: view) ?? 1f)));
        WriteFlag(block: block, offset: Offset(member: SdfWorldPackage.ShadePrograms), value: frame.ShadePrograms);
        WriteShadeDefault(block: block, first: tables.ShadeDefaultFirst, program: frame.ShadeDefault);
        // The bits as a float, exact at their few small values; the kernels read them back with uint().
        WriteSingle(block: block, offset: (Offset(member: SdfWorldPackage.ShadeDemand) + 12), value: tables.ShadeDefaultReady);
        WriteUInt32(block: block, offset: ShadeView, value: (frame.ShadePrograms ? tables.ShadeViewOf(view: view) : 0u));
        WriteUInt32(block: block, offset: ShadeGloss, value: (frame.ShadePrograms ? tables.ShadeGlossOf(view: view) : 0u));
        WriteSingle(block: block, offset: StyleMode, value: frame.Styled.Mode);
        // One unit for a line's width, the display pixel: a view shown at its own output spans one over its render
        // grid, and a view rendered into an image apart from the output (a window fitted to its glass, a camera filmed
        // for a screen) the height its picture is shown at over its render rows.
        WriteSingle(block: block, offset: DisplayPixels, value: (((snapshot.DemandHeight > 0f) && (height > 0u))
            ? (snapshot.DemandHeight / height)
            : ((float)(1d / snapshot.RenderGrid))));
        WriteSingle(block: block, offset: (DisplayPixels + sizeof(float)), value: snapshot.DemandHeight);
        WriteFlag(block: block, offset: InkEdges, value: ((ShadeReadsOf(frame: frame, view: view) & SdfShadeReads.Edges) != 0));
        // How much of its own exposure the view applies to the light it shaded: all of it for a view shown as it is, the
        // window share for one a window shows, and none for a sky layer's geometry, which its consumer's sky composes
        // in nits beside its own layers and exposes with them (SdfWorldPasses' Converts).
        WriteSingle(block: block, offset: ExposeShare, value: (snapshot.Quality.GeometryOnly ? 0f : (snapshot.Unexposed ? Math.Clamp(value: snapshot.WindowAdaptation, min: 0f, max: 1f) : 1f)));
        // A reused view slot can still carry a live reader's last camera sample and meter. The sky consumer
        // exposes the product, so no sample of the shared world's light volume enters its pass.
        var meter = (product ? null : tables.Exposures);

        WriteSingle(block: block, offset: AirLight, value: (meter?.AirLightOf(view: view) ?? 0f));
        WriteSingle(block: block, offset: MeterLuminance, value: (meter?.MeteredOf(view: view) ?? 0f));
        Span<Vector4> meterLight = stackalloc Vector4[6];

        if (meter is null) { meterLight.Clear(); } else { meter.LightOf(rows: meterLight, view: view); }
        for (var axis = 0; (axis < 6); axis++) { WriteVector4(block: block, offset: (MeterLight + (axis * 16)), value: meterLight[axis]); }
        WriteSingle(block: block, offset: LocalAdaptation, value: ((!product && (frame.Exposure.Mode == SdfExposureMode.Auto)) ? Math.Clamp(value: frame.Exposure.Local, min: 0f, max: 1f) : 0f));
        WriteSingle(block: block, offset: LocalReflectance, value: ((float.IsFinite(f: frame.Exposure.LocalReflectance) && (frame.Exposure.LocalReflectance > 0f)) ? frame.Exposure.LocalReflectance : SdfExposure.DefaultLocalReflectance));
        WriteSingle(block: block, offset: LocalAdaptationRange, value: ((float.IsFinite(f: frame.Exposure.LocalRange) && (frame.Exposure.LocalRange >= 0f)) ? frame.Exposure.LocalRange : SdfExposure.DefaultLocalRange));
        WriteSingle(block: block, offset: SkyPeakLuminance, value: (tables.Exposures?.SkyPeakLuminance ?? 0f));
        WriteSingle(block: block, offset: FlowClock, value: FlowClockOf(frame: frame));
        WriteVector4(block: block, offset: WorldLanes, value: WorldLanesOf(frame: frame));
        for (var slot = 0; (slot < SdfShadowSlots.MaxSlots); slot++) {
            WriteUInt32(block: block, offset: (ShadowSlots + (slot * sizeof(int))), value: (product ? uint.MaxValue : unchecked((uint)lights.ShadowSlots[slot])));
        }
        WriteUInt32(block: block, offset: ShadowSlotCount, value: (product ? 0u : ((uint)lights.ShadowSlots.SlotCount)));
        for (var role = 0; (role < 4); role++) {
            WriteUInt32(block: block, offset: (ShadowRoles + (role * sizeof(int))), value: unchecked((uint)((!product && (role < SdfShadowSlots.Roles)) ? lights.RoleSlot(role: role) : -1)));
        }
        WriteUInt32(block: block, offset: ShadowFadeCount, value: (product ? 0u : ((uint)lights.ShadowSlots.FadeCount)));
        WriteSingle(block: block, offset: CurvatureCavity, value: curvature.Cavity);
        WriteSingle(block: block, offset: CurvatureRim, value: curvature.Rim);
        WriteSingle(block: block, offset: CurvatureInk, value: curvature.Ink);
        WriteSingle(block: block, offset: CurvatureInkLow, value: curvature.InkLow);
        WriteSingle(block: block, offset: CurvatureInkHigh, value: curvature.InkHigh);
        WriteVector3(block: block, offset: CurvatureInkColor, value: curvature.InkColor);
        var grid = snapshot.Grid;

        WriteUInt32(block: block, offset: GridFlags, value: ((uint)grid.Flags));
        WriteSingle(block: block, offset: GridPlaneY, value: grid.PlaneY);
        WriteSingle(block: block, offset: GridLineWidth, value: grid.LineWidth);
        WriteVector3(block: block, offset: GridWorldPitch, value: grid.WorldPitch);
        WriteVector3(block: block, offset: GridObjectOrigin, value: grid.ObjectOrigin);
        WriteVector3(block: block, offset: GridObjectPitch, value: grid.ObjectPitch);
        WriteSingle(block: block, offset: GridObjectFrame, value: grid.ObjectFrame.X);
        WriteSingle(block: block, offset: (GridObjectFrame + sizeof(float)), value: grid.ObjectFrame.Y);
        WriteSingle(block: block, offset: (GridObjectFrame + (2 * sizeof(float))), value: grid.ObjectFrame.Z);
        WriteSingle(block: block, offset: (GridObjectFrame + (3 * sizeof(float))), value: grid.ObjectFrame.W);
        WriteSingle(block: block, offset: GridObjectPatchRadius, value: grid.ObjectPatchRadius);
        WriteVector3(block: block, offset: GridWorldOrigin, value: grid.WorldOrigin);
        WriteSingle(block: block, offset: GridWorldFrame, value: grid.WorldFrame.X);
        WriteSingle(block: block, offset: (GridWorldFrame + sizeof(float)), value: grid.WorldFrame.Y);
        WriteSingle(block: block, offset: (GridWorldFrame + (2 * sizeof(float))), value: grid.WorldFrame.Z);
        WriteSingle(block: block, offset: (GridWorldFrame + (3 * sizeof(float))), value: grid.WorldFrame.W);
        WriteSingle(block: block, offset: GridMajorEvery, value: grid.Look.MajorEvery);
        WriteSingle(block: block, offset: GridReach, value: grid.Look.Reach);
        WriteVector4(block: block, offset: GridWorldColor, value: grid.Look.WorldColor);
        WriteVector4(block: block, offset: GridObjectColor, value: grid.Look.ObjectColor);
        WriteVector4(block: block, offset: GridCursor, value: grid.Cursor);
        WriteVector4(block: block, offset: GridCursorColor, value: grid.Look.CursorColor);
        WriteVector4(block: block, offset: GridMark, value: grid.Mark);
        WriteVector4(block: block, offset: GridMarkColor, value: grid.Look.MarkColor);
        WriteVector4(block: block, offset: FieldPlane, value: tables.Field.Plane);
        WriteVector4(block: block, offset: FieldStyle, value: tables.Field.Style);
        WriteVector4(block: block, offset: FieldScope, value: tables.Field.Scope);
        WriteFlag(block: block, offset: DisableSoftShadows, value: quality.DisableSoftShadows);
        var obscurance = frame.Settings.AmbientObscurance;

        WriteFlag(block: block, offset: DisableAmbientOcclusion, value: (quality.DisableAmbientOcclusion || !obscurance.IsEnabled));
        WriteVector3(block: block, offset: AmbientObscurance, value: new Vector3(x: obscurance.Radius, y: obscurance.Strength, z: obscurance.DistanceShare));
        var surface = (frame.Settings.SurfaceQuality ?? SdfSurfaceQuality.Default);
        // The cell one occlusion evaluation and one blocker search serve is what the tolerance shares a smooth light
        // term across, and the taps each reads are what it asks of the term. Packing, read by the surface and glass
        // kernels: x the cell and the occlusion's rays above it, y the cell and the blocker search's taps above it, z
        // the filter's taps and the frost's above them.
        var tolerance = frame.Settings.Tolerance;
        var cell = ((uint)tolerance.LightCell);
        var shadowTaps = ((uint)SdfSurfaceQuality.ShadowTaps(tolerance: tolerance));

        WriteUInt32(block: block, offset: SurfaceQuality, value: cell | (((uint)SdfSurfaceQuality.AoSamples(tolerance: tolerance)) << 8));
        WriteUInt32(block: block, offset: (SurfaceQuality + sizeof(uint)), value: cell | (shadowTaps << 8));
        WriteUInt32(block: block, offset: (SurfaceQuality + (2 * sizeof(uint))), value: shadowTaps | (((uint)SdfSurfaceQuality.GlassFrostTaps(tolerance: tolerance)) << 8));
        WriteSingle(block: block, offset: (SurfaceQuality + (3 * sizeof(uint))), value: surface.ShadowContactTexels);
        WriteVector4(block: block, offset: ScreenStandby, value: frame.Settings.ScreenStandby);
        WriteFlag(block: block, offset: GeometryOnly, value: quality.GeometryOnly);
        WriteSingle(block: block, offset: ScreenFidelity, value: Math.Clamp(max: 1f, min: 0f, value: snapshot.ScreenFidelity));
        WriteVector3(block: block, offset: StampFade, value: new System.Numerics.Vector3(x: snapshot.StampFade.FirstSlot, y: snapshot.StampFade.SlotCount, z: snapshot.StampFade.Opacity));
        WriteVector4(block: block, offset: Preview, value: new Vector4(x: snapshot.Preview.FirstSlot, y: snapshot.Preview.SlotCount, z: snapshot.Preview.Opacity, w: snapshot.Preview.TintShare));
        WriteVector3(block: block, offset: PreviewTint, value: snapshot.Preview.Tint);
        // A disabled overlay writes zeros, which no slot falls inside (sdfViewPoseSlot). The fourth word is the first vertex
        // of the pose set the upload posed through the view's overlay (SdfMeshPosed).
        var overlay = ((snapshot.PoseOverlay.SlotCount > 0) ? snapshot.PoseOverlay : default);

        WriteUInt32(block: block, offset: PoseOverlay, value: ((uint)overlay.FirstSlot));
        WriteUInt32(block: block, offset: (PoseOverlay + sizeof(uint)), value: ((uint)overlay.SlotCount));
        WriteUInt32(block: block, offset: (PoseOverlay + (2 * sizeof(uint))), value: ((uint)overlay.OverlaySlot));
        WriteUInt32(block: block, offset: (PoseOverlay + (3 * sizeof(uint))), value: (tables.PosedVertices * ((uint)SdfPoseOverlay.SetOf(views: frame.Views, view: view))));
    }

    // What a view's shading reads: its own bindings' where it binds its materials a program of its own, else the palette's
    // under the frame's default. A view decides its own edge search by it, so only a view whose programs draw ink searches.
    internal static SdfShadeReads ShadeReadsOf(SdfFrame frame, int view) => ((frame.ShadeBindingsOf(view: view) is { } bindings)
        ? bindings.Reads
        : frame.Program.Appearance.ResolveShadeReads(frame.ShadePrograms, frame.ShadeDefault));
    // What any view of the frame reads: the values one frame carries for every view (its clock and world lanes) follow it.
    internal static SdfShadeReads ShadeReadsOf(SdfFrame frame) {
        var reads = frame.Program.Appearance.ResolveShadeReads(frame.ShadePrograms, frame.ShadeDefault);

        for (var view = 0; (view < frame.Views.Count); view++) {
            if (frame.ShadeBindingsOf(view: view) is { } bindings) { reads |= bindings.Reads; }
        }

        return reads;
    }
    // The flow layer's clock at the frame's presented tick (SdfFlow.Clock): the one value the flow layer's phase, and the
    // lean of a bent draw (SdfMeshDraw.Bend), enter the kernels through. Zero for a program with no flow and no bent draw,
    // so its views stand while nothing else changes.
    internal static float FlowClockOf(SdfFrame frame) =>
        ((frame.HasMeshBend || ((ShadeReadsOf(frame: frame) & SdfShadeReads.Clock) != 0)) ? SdfFlow.Clock(seconds: frame.Clock.Integrate(modulus: SdfFlow.ClockPeriodSeconds, ratePerSecond: 1d)) : 0f);
    // The world's render lanes (SdfFrame.WorldLanes): the one value a world lane enters the kernels through. Zero for a
    // frame whose program materials and volumes read none, so its views stand while the world's state moves.
    internal static Vector4 WorldLanesOf(SdfFrame frame) {
        if (frame.HasMeshBend || ((ShadeReadsOf(frame: frame) & SdfShadeReads.WorldLanes) != 0)) { return frame.WorldLanes; }
        var volumes = frame.Volumes;

        for (var i = 0; (i < volumes.Count); i++) {
            if (volumes[i].IntensityLane >= SdfLanes.FirstWorld) { return frame.WorldLanes; }
        }

        return Vector4.Zero;
    }

    // The offset a pass-block member lies at.
    private static int Offset(string member) =>
        ((int)Layout.BlockOffsetOf(member: member));
    private static void WriteFlag(Span<byte> block, int offset, bool value) =>
        WriteUInt32(
            block: block,
            offset: offset,
            value: (value ? 1u : 0u)
        );
}
