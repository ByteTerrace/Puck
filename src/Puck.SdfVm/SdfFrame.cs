using Puck.Abstractions.Collections;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>Describes one viewport slot of an SDF frame: an SDF camera render into the view's own output image, and the
/// normalized display region a host places that output in. Producers fit these values directly into reusable lists. A pass reads
/// one in place through <see cref="SdfFrame.ViewAt"/>. A reader retaining a view across frames takes a copy.</summary>
/// <param name="Camera">The camera used to render the view.</param>
/// <param name="Region">The view's normalized display region, which sizes its output when no host asks for an
/// extent (the render graph's scheduled extent).</param>
public readonly record struct SdfViewSnapshot(CameraSnapshot Camera, NormalizedRect Region) {
    /// <summary>Gets a view of nothing, the default camera over an empty region, which a slot that resolves no view yet
    /// reads.</summary>
    public static readonly SdfViewSnapshot None = new(Camera: default, Region: default);
    /// <summary>The camera's resolved optical scatter; absent on intermediate transport views.</summary>
    public CameraBloom? Bloom { get; init; }
    /// <summary>The resolved cost gate. Off allocates no pyramid.</summary>
    public BloomQuality BloomQuality { get; init; }
    /// <summary>A screen-door fade of one stamp's transform-slot range in this view only. Default draws every stamp.</summary>
    public SdfStampFade StampFade { get; init; }
    /// <summary>The preview copies this view alone shows (<see cref="SdfMeshInstance.Preview"/>). Default shows none.</summary>
    public SdfPreview Preview { get; init; }
    /// <summary>A pose of one stamp drawn in this view only: its transform slots read their rows from the overlay's rows.
    /// Default reads every slot's own row.</summary>
    public SdfPoseOverlay PoseOverlay { get; init; }
    /// <summary>Gets the audience whose disclosure this view draws (<see cref="SdfMeshAudience"/>): zero, the default, for
    /// the residency's own viewers, otherwise a viewer of another disclosure, whose view selects the neutral draws and
    /// those tagged for its audience alone.</summary>
    public byte Audience { get; init; }
    /// <summary>Gets the settled product this view alone draws from its world's shared tables. A regular view reads
    /// only the world's rows. A product view reads only the overlay rows, independently of its audience.</summary>
    public SdfFarProduct? FarOverlay { get; init; }

    /// <summary>The screen bindings selected for this view at capture.</summary>
    public ISdfViewScreens? ScreenBindings { get; init; }

    /// <summary>The infinity layers fitted to this consumer's camera, identified by their authored names.
    /// Their producer names identify existing render-graph outputs; the sky recorder binds them under the frame's
    /// graph-read leases. Empty means no fitted infinity image. The residency's authored sky remains shared.</summary>
    public IReadOnlyList<SdfSkyViewBinding> SkyViews { get; init; } = [];

    /// <summary>The camera's cut revision, moved when its framing is reseeded or a layout slot changes its source.</summary>
    public long CutRevision { get; init; }
    /// <summary>The object whose view the slot shows (a seat's camera rig, a named camera, a screen's camera
    /// registration), the same object for as long as the slot shows that view, or <see langword="null"/> when the cut
    /// revision alone tells the slot's views apart. A residency's per-view state keyed by slot (an exposure and the
    /// readings in flight for it) starts a new generation when another source or cut takes the slot, so state one view
    /// left never lands on another (<see cref="SdfViewExposures.GenerationOf"/>).</summary>
    public object? Source { get; init; }
    // Readings belong to the same view only while its source object and cut revision both stand.
    internal ReferenceRevision Cut => new(Source, CutRevision);

    /// <summary>The pixels high the mesh demand measures the view's projected sizes in (<see cref="SdfMeshDemand"/>)
    /// when the view renders into an image apart from the residency's output: a camera filmed for a screen its own
    /// image's height, and a window fitted to its glass the display pixels the glass spans from the viewer's eye, since
    /// its image is the viewer's own view carried through the glass. Zero, the default, for a view whose region places
    /// it in the residency's output.</summary>
    public float DemandHeight { get; init; }
    /// <summary>The seat's projected displacement in this scene. Only mesh
    /// and light demand use it. It does not move the rendered view.</summary>
    public System.Numerics.Vector3 DemandLead { get; init; }
    /// <summary>Display pixels high as seen through the last composed graph. Zero means no path to the display.
    /// Absent when the presenter has no graph reading for this view.</summary>
    public float? DisplayHeight { get; init; }
    /// <summary>Whether a display can read this view in its own residency. An unmeasured view keeps its region.</summary>
    public bool HasDisplayDemand => !Elsewhere && Region.Height > 0f && DisplayHeight is not <= 0f;
    /// <summary>Whether this view can read the world's shadow cascades at its selected quality.</summary>
    public bool ReadsShadows => HasDisplayDemand && !Quality.DisableSoftShadows;
    /// <summary>The view's far distance. Zero uses the scene's distance.</summary>
    public float FarDistance { get; init; }
    public float FarDistanceOf(float sceneDistance) => FarDistance > 0f ? FarDistance : sceneDistance;

    /// <summary>Returns the height at which an image can show detail, bounded by its render resolution and its readers.</summary>
    public float DetailHeight(uint height) {
        var native = DemandHeight > 0f ? DemandHeight : Region.Height * height;
        return DisplayHeight is { } shown ? MathF.Min(native, shown) : native;
    }
    /// <summary>The part of the glass a window's image spans when its frustum is fitted to the part of the glass its
    /// viewer sees: the rectangle's left, top, right and bottom in the glass's image coordinates, each in [0, 1]. The
    /// views that sample the image map it onto that rectangle (<see cref="SdfWorldPasses"/>), whatever frame it was
    /// rendered in. Zero, the default, and the unit rectangle span the whole glass.</summary>
    public System.Numerics.Vector4 ImageWindow { get; init; }

    /// <summary>The render-scale ceiling in (0, 1], quantized by <see cref="RenderGraphExtent"/> into
    /// <see cref="RenderCeiling"/>. Scratch is allocated at that fraction of the view's output extent; its published
    /// output keeps its full extent. Zero or less reads as native.</summary>
    public float RenderScale { get; init; } = 1f;

    /// <summary>This frame's render scale inside the ceiling, quantized by <see cref="RenderGraphExtent"/> and bounded by
    /// <see cref="RenderCeiling"/> into <see cref="RenderGrid"/>. Zero uses the ceiling. It moves the render grid and
    /// nothing else: no allocation, fragment or graph follows it, so it can change every frame (a layout transition's
    /// dip). A view whose ceiling is native reconstructs nothing, so it renders its output grid and ignores this.</summary>
    public float ResolvedRenderScale { get; init; }
    /// <summary>The spatial reconstruction sharpness, from zero for bilinear to one for clamped Catmull-Rom.</summary>
    public float UpscaleSharpness { get; init; }
    /// <summary>Gets the allocation ceiling as a fraction of the output on each axis: <see cref="RenderScale"/>
    /// quantized, one for a scale of zero or less. It alone chooses whether the view reconstructs
    /// (<see cref="Reconstructs"/>) and sizes its scratch.</summary>
    public double RenderCeiling => RenderGraphExtent.Quantize(fraction: ((RenderScale > 0f) ? RenderScale : 1f));
    /// <summary>Gets whether the view renders a grid below its output and reconstructs it: exactly when
    /// <see cref="RenderCeiling"/> is below one.</summary>
    public bool Reconstructs => (RenderCeiling < 1d);
    /// <summary>Gets this frame's render grid as a fraction of the output on each axis: one for a view that does not
    /// reconstruct, otherwise <see cref="ResolvedRenderScale"/> quantized and bounded by <see cref="RenderCeiling"/>, or
    /// the ceiling when that is zero or less.</summary>
    public double RenderGrid => GridOf(renderScale: RenderScale, resolvedRenderScale: ResolvedRenderScale);
    /// <summary>The render grid a view with these scales renders (<see cref="RenderGrid"/>), for a reader that has the
    /// scales but no view, so it builds none.</summary>
    /// <param name="renderScale">The ceiling, as <see cref="RenderScale"/>.</param>
    /// <param name="resolvedRenderScale">This frame's scale inside it, as <see cref="ResolvedRenderScale"/>.</param>
    public static double GridOf(float renderScale, float resolvedRenderScale) {
        var ceiling = RenderGraphExtent.Quantize(fraction: ((renderScale > 0f) ? renderScale : 1f));

        return ((ceiling >= 1d)
            ? 1d
            : ((resolvedRenderScale > 0f)
                ? Math.Min(val1: RenderGraphExtent.Quantize(fraction: resolvedRenderScale), val2: ceiling)
                : ceiling));
    }

    /// <summary>The editor grid the view draws, which its pass block carries (<see cref="SdfFrameBlock"/>); a view that
    /// draws none carries <see cref="GridOverlayState.Hidden"/>.</summary>
    public GridOverlayState Grid { get; init; } = GridOverlayState.Hidden;

    /// <summary>The quality the view renders at. Each view's pass block carries its own, so views of one frame, and of
    /// one residency, render the same scene at different cost. The default is full quality.</summary>
    public SdfViewQuality Quality { get; init; }
    /// <summary>The view's own shade program, which every surface the view shows wears (<see cref="SdfViewShade"/>), or
    /// <see langword="null"/>, the default, for a view whose surfaces wear their materials' own.</summary>
    public SdfViewShade? Shade { get; init; }
    /// <summary>The trail a temporally resolved view keeps of the surfaces its pixels uncover (<see cref="SdfViewTrail"/>);
    /// the default keeps none.</summary>
    public SdfViewTrail Trail { get; init; }
    /// <summary>The volume about the view's centre ray whose surfaces the view does not draw (<see cref="SdfViewClip"/>);
    /// the default clips nothing.</summary>
    public SdfViewClip Clip { get; init; }
    /// <summary>The view's screen fidelity, from 0 to 1, which its pass block carries
    /// (<c>SdfWorldPackage.ScreenFidelity</c>): the share of a screen's own pixels that reaches the view untouched, past
    /// a screen material's treatment (scanlines, subpixel stripes, vignette, glint and edge mask), and past camera bloom and the world's atmosphere. A seat
    /// framing the screen it engaged carries its ease's weight; the default, 0, is the in-world look.</summary>
    public float ScreenFidelity { get; init; }
    /// <summary>Whether the view publishes the luminance it shades for a window: a window's view of the world beyond its
    /// glass, or a sky layer's view of another world, whose consumer shows it in its own scene. Such a view applies its
    /// <see cref="WindowAdaptation"/> share of its exposure and the consumer the rest of its own. The default,
    /// <see langword="false"/>, exposes the view by the frame's <see cref="SdfFrame.Exposure"/> whole, and its display
    /// pass converts it for the display.</summary>
    public bool Unexposed { get; init; }
    /// <summary>The share, in [0, 1], of its own exposure an <see cref="Unexposed"/> window view applies before
    /// publishing its image. Zero (the neutral default) publishes physical unadapted radiance.</summary>
    public float WindowAdaptation { get; init; }
    /// <summary>Whether another residency renders the view: a seat presented in another world keeps its view's place
    /// among its own world's views while that world's scene renders it, its camera in that world's coordinates. The
    /// frame's own residency draws nothing for such a view: its irradiance window, which follows the first view, holds
    /// where it stood while that view is such a view, and it meters no exposure for one. The default,
    /// <see langword="false"/>, is a view the frame's residency renders.</summary>
    public bool Elsewhere { get; init; }
}
/// <summary>A view-local stamp fade. The shared transforms, mirrors, portal views and shadow casters remain intact.</summary>
/// <param name="FirstSlot">The stamp's first dynamic-transform slot.</param>
/// <param name="SlotCount">The number of slots owned by the stamp; zero disables fading.</param>
/// <param name="Opacity">The screen coverage, from zero (hidden) to one (solid).</param>
public readonly record struct SdfStampFade(int FirstSlot, int SlotCount, float Opacity) {
    /// <summary>Whether this fade leaves the stamp partly visible. A fully hidden stamp is omitted
    /// in mesh selection, so only a partial fade can cut holes in a selected draw.</summary>
    public bool IsPartial => (SlotCount > 0) && (Opacity > 0f) && (Opacity < 1f);
}
/// <summary>The preview copies one view shows: a preview copy (<see cref="SdfMeshInstance.Preview"/>) is drawn only by a
/// view whose range holds its root slot, so a seat sees what it is about to place and no other view, shadow or
/// reflection does. Presentation only.</summary>
/// <param name="FirstSlot">The first root transform slot of the view's preview copies.</param>
/// <param name="SlotCount">The number of slots; zero shows none.</param>
/// <param name="Opacity">The copies' screen coverage, from zero (hidden) to one (solid).</param>
/// <param name="Tint">The color the copies are tinted toward, display-referred linear RGB.</param>
/// <param name="TintShare">How far the copies' shaded color is replaced by <paramref name="Tint"/>, from zero (the
/// creation as it is lit) to one.</param>
public readonly record struct SdfPreview(int FirstSlot, int SlotCount, float Opacity, System.Numerics.Vector3 Tint, float TintShare);
/// <summary>The trail a temporally resolved view keeps (<c>SdfWorldPackage.HistoryTrail</c>): a pixel that uncovers
/// another surface (one the view's clip uncovered, or one a moving body left) keeps a share of the colour that stood there
/// and fades it at the trail's half-life, as a deliberate look, where a view with no trail shows the uncovered surface at
/// once. The default keeps none.</summary>
/// <param name="Strength">The share, in [0, 1], of the earlier colour an uncovered pixel keeps.</param>
/// <param name="HalfLifeSeconds">The seconds in which a trail's share halves.</param>
public readonly record struct SdfViewTrail(float Strength, float HalfLifeSeconds) {
    // The least share the resolve's trail mark holds (sixty-thirds), below which a trail has ended.
    private const float LeastShare = (1f / 63f);

    /// <summary>Gets whether the view keeps a trail.</summary>
    public bool IsKept => ((Strength > 0f) && (HalfLifeSeconds > 0f) && float.IsFinite(f: Strength) && float.IsFinite(f: HalfLifeSeconds));

    /// <summary>Returns the pass-block value of the trail for a render that follows the preceding one by
    /// <paramref name="seconds"/>: the share an uncovered pixel keeps, and the share of a trail the render keeps; zero
    /// for a view that keeps none.</summary>
    /// <param name="seconds">The seconds since the view's preceding render, zero or more.</param>
    /// <returns>The value.</returns>
    public System.Numerics.Vector2 ForRender(float seconds) => (IsKept
        ? new System.Numerics.Vector2(x: Math.Clamp(value: Strength, min: 0f, max: 1f), y: MathF.Pow(x: 2f, y: (-MathF.Max(x: 0f, y: (float.IsFinite(f: seconds) ? seconds : 0f)) / HalfLifeSeconds)))
        : System.Numerics.Vector2.Zero);
    /// <summary>Returns the renders a trail lasts on a display paced at a rate: the frames its share takes to fall from
    /// <see cref="Strength"/> below the least share the resolve holds, at least one; zero for a view that keeps none. A
    /// view renders through them after a change, so a trail fades out rather than standing part-faded.</summary>
    /// <param name="displayHertz">The presented frames a second, or zero when it is unknown or unbounded, which counts as
    /// <see cref="SdfTemporalHistory.RecurringFrames"/> a second.</param>
    /// <returns>The renders.</returns>
    public uint Renders(int displayHertz) {
        if (!IsKept || (Strength <= LeastShare)) { return 0u; }

        var seconds = (HalfLifeSeconds * MathF.Log2(x: (MathF.Min(x: Strength, y: 1f) / LeastShare)));
        var rate = ((displayHertz > 0) ? displayHertz : SdfTemporalHistory.RecurringFrames);

        return (uint)Math.Clamp(value: Math.Ceiling(a: (seconds * rate)), min: 1d, max: uint.MaxValue);
    }
}
/// <summary>A view's clip (<c>SdfWorldPackage.ViewClip</c>): the volume about the view's centre ray, from its eye to
/// <paramref name="Depth"/> along the forward axis, whose surfaces the view's opaque mesh raster discards, so what stands
/// behind them inside the volume is seen and everything outside it (the ground beside the line of sight) draws as usual.
/// Its radius is <paramref name="Radius"/> at the eye and grows by <paramref name="Spread"/> a unit of depth, so a zero
/// spread is a cylinder and a zero radius a cone. The default clips nothing.</summary>
/// <param name="Depth">The volume's depth from the eye along the forward axis, in world units; zero or less clips
/// nothing.</param>
/// <param name="Radius">The volume's radius at the eye, in world units.</param>
/// <param name="Spread">The radius the volume gains a world unit of depth.</param>
public readonly record struct SdfViewClip(float Depth, float Radius, float Spread);
/// <summary>A view-local pose overlay: the slots of one stamp read their dynamic-transform rows from another range of
/// the same table, which holds that stamp posed for this view alone (<c>frame/sdf-mesh-skin.hlsli</c>,
/// <c>sdfViewPoseSlot</c>). Every reader of the shared rows (the other views, mirrors and portals, the host's anchors and
/// picking) reads the stamp's own rows; only the draws this view rasterizes, and the shading of their pixels, read the
/// overlay.</summary>
/// <param name="FirstSlot">The stamp's first dynamic-transform slot.</param>
/// <param name="SlotCount">The number of slots the overlay replaces; zero disables it.</param>
/// <param name="OverlaySlot">The first row of the overlay's range, which holds the replacement for
/// <paramref name="FirstSlot"/> and the rows after it in order.</param>
public readonly record struct SdfPoseOverlay(int FirstSlot, int SlotCount, int OverlaySlot) {
    /// <summary>Returns the pose set a frame's view reads its posed draws' vertices from (<see cref="SdfMeshPosed"/>):
    /// zero, the shared rows', for a view with no overlay, else one more than the place of its overlay among the distinct
    /// overlays the views up to it carry. The residency's upload poses each set through its overlay
    /// (<see cref="OverlayOf"/>), and the view's pass block names the set it reads, both from this.</summary>
    /// <param name="views">The frame's views.</param>
    /// <param name="view">The view's index among <paramref name="views"/>.</param>
    /// <returns>The set.</returns>
    public static int SetOf(IReadOnlyList<SdfViewSnapshot> views, int view) {
        ArgumentNullException.ThrowIfNull(argument: views);

        var overlay = views[view].PoseOverlay;

        if (overlay.SlotCount <= 0) { return 0; }

        var set = 0;

        for (var index = 0; (index <= view); index++) {
            if (FirstAt(views: views, index: index)) {
                set++;
                if (views[index].PoseOverlay == overlay) { return set; }
            }
        }

        return set;
    }
    /// <summary>Returns how many pose sets a frame's views read: the shared rows' and one a distinct overlay.</summary>
    /// <param name="views">The frame's views.</param>
    /// <returns>The sets, at least one.</returns>
    public static int SetCount(IReadOnlyList<SdfViewSnapshot> views) {
        ArgumentNullException.ThrowIfNull(argument: views);

        var sets = 1;

        for (var index = 0; (index < views.Count); index++) {
            if (FirstAt(views: views, index: index)) { sets++; }
        }

        return sets;
    }
    /// <summary>Returns the overlay a pose set is posed through: none for set zero, else the overlay of the first view that
    /// reads the set (<see cref="SetOf"/>).</summary>
    /// <param name="views">The frame's views.</param>
    /// <param name="set">The set, below <see cref="SetCount"/>.</param>
    /// <returns>The overlay, or the default, which replaces no slot.</returns>
    public static SdfPoseOverlay OverlayOf(IReadOnlyList<SdfViewSnapshot> views, int set) {
        ArgumentNullException.ThrowIfNull(argument: views);

        var seen = 0;

        for (var index = 0; ((index < views.Count) && (set > 0)); index++) {
            if (FirstAt(views: views, index: index) && (++seen == set)) { return views[index].PoseOverlay; }
        }

        return default;
    }
    // Whether a view carries an overlay no view before it carries.
    private static bool FirstAt(IReadOnlyList<SdfViewSnapshot> views, int index) {
        var overlay = views[index].PoseOverlay;

        if (overlay.SlotCount <= 0) { return false; }
        for (var before = 0; (before < index); before++) {
            if (views[before].PoseOverlay == overlay) { return false; }
        }

        return true;
    }
}
/// <summary>One infinity layer's fitted sampling parameters and the render-graph image this consumer reads.</summary>
/// <param name="Layer">The infinity layer's unique authored name.</param>
/// <param name="Parameters">The sampling basis and rectangle fitted to this consumer. The sky retains the
/// authored fallback, intensity and coverage.</param>
/// <param name="Producer">The instance whose completed output supplies the image, or null while the layer draws its fallback.</param>
public readonly record struct SdfSkyViewBinding(string Layer, SdfSkyView Parameters, string? Producer);
/// <summary>The quality levers one view renders with: each trades a shading term's cost against its fidelity. The
/// default is full quality, every term on, and no temporal reconstruction. The pass block carries each shading lever
/// under its own name (<see cref="SdfFrameBlock"/>), and the view's cadence signature folds it, so a change renders the
/// view again; <see cref="Temporal"/> chooses the view's fragment instead.</summary>
public readonly record struct SdfViewQuality {
    /// <summary>The sky field's grid fraction: one or one half; zero selects the full default.
    /// It changes neither the scene render grid nor retained field allocation capacity.</summary>
    public float SkyFieldScale { get; init; }
    /// <summary>Gets the validated sky field fraction, with the default zero reading as one.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The field scale is neither zero, one nor one half.</exception>
    public float SkyFieldFraction => SkyFieldScale switch {
        0f or 1f => 1f,
        .5f => .5f,
        _ => throw new ArgumentOutOfRangeException(paramName: nameof(SkyFieldScale)),
    };
    /// <summary>Gets the output pixels a texel of the particles' light spans along each side: one draws a particle as thin
    /// as a pixel at four times the buffer and its atomics, two draws it at least two pixels wide; zero reads as two.</summary>
    public int ParticleLightTexel { get; init; }
    /// <summary>Gets the validated particle light texel, with the default zero reading as two.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The texel is neither zero, one nor two.</exception>
    public int ParticleLightTexelPixels => ParticleLightTexel switch {
        0 or 2 => 2,
        1 => 1,
        _ => throw new ArgumentOutOfRangeException(paramName: nameof(ParticleLightTexel)),
    };
    /// <summary>Publishes only geometry, with premultiplied color and its coverage in alpha, for a far sky layer.
    /// The composite omits background sky and air on uncovered rays. Restrictions retain the consumer's output form.</summary>
    public bool GeometryOnly { get; init; }
    /// <summary>Gets whether the view skips ambient occlusion: the surface pass writes an occlusion of one, so creases
    /// read brighter. The pass block carries it as <c>disableAmbientOcclusion</c>.</summary>
    public bool DisableAmbientOcclusion { get; init; }
    /// <summary>Gets whether the view skips shadows: the shadow cascades do not render and every light goes unshadowed.
    /// The pass block carries it as <c>disableSoftShadows</c>.</summary>
    public bool DisableSoftShadows { get; init; }
    /// <summary>Gets the texels along each side of the view's shadow cascades while it renders shadows: its fragment
    /// allocates cascades of that size, so a change rebuilds the view's graph. The default is
    /// <see cref="SdfShadowResolution.Full"/>.</summary>
    public SdfShadowResolution ShadowResolution { get; init; }
    /// <summary>Gets whether the view asks for temporal reconstruction: it runs the temporal fragment
    /// (<c>SdfWorldPackage.TemporalFragment</c>), jitters its samples and resolves them over its history into its
    /// output, at native or reduced render scale. Its costs are the resolve's dispatch and the history's bytes and
    /// barriers. The default asks for none.</summary>
    public bool Temporal { get; init; }

    /// <summary>Returns this quality with another's restrictions added: a term either skips stays skipped, the cascades
    /// take the coarser of the two resolutions, and the view reconstructs over time only when both ask. Neither can lift a
    /// restriction the other set.</summary>
    /// <param name="other">The restrictions to add.</param>
    /// <returns>The restricted quality.</returns>
    public SdfViewQuality Restrict(in SdfViewQuality other) => new() {
        SkyFieldScale = MathF.Min(x: SkyFieldFraction, y: other.SkyFieldFraction),
        ParticleLightTexel = Math.Max(val1: ParticleLightTexelPixels, val2: other.ParticleLightTexelPixels),
        GeometryOnly = GeometryOnly,
        DisableAmbientOcclusion = (DisableAmbientOcclusion || other.DisableAmbientOcclusion),
        DisableSoftShadows = (DisableSoftShadows || other.DisableSoftShadows),
        ShadowResolution = ((SdfShadowResolution)Math.Max(val1: ((int)ShadowResolution), val2: ((int)other.ShadowResolution))),
        Temporal = (Temporal && other.Temporal),
    };
}
/// <summary>Contains the scene program and presentation state consumed by one SDF render frame: its per-frame
/// <see cref="Content"/> and its slow-changing <see cref="Settings"/>, both held by value, the geometry its composition
/// publishes beside the program, and the rows the mesh dresser dressed it into.</summary>
/// <remarks>A producer that captures every frame owns one frame through its <see cref="Writer"/> and writes it again for
/// each capture, so capturing allocates nothing; only the writer's holder can change it, and no consumer can. A frame a
/// source returns is borrowed until the source's next capture: a consumer that keeps it longer copies it into a frame of
/// its own (<see cref="Writer.CopyFrom(SdfFrame)"/>), as <see cref="SdfWorldResidency"/> does for the frame it renders.
/// The constructor and the init accessors make a frame of its own, for a one-off frame or a test.</remarks>
/// <param name="Program">The SDF program to render.</param>
/// <param name="ProgramChanged">Whether the renderer must upload <paramref name="Program"/> for this frame.</param>
/// <param name="Views">The camera views to render, each into its own output.</param>
/// <param name="Time">The presentation time in seconds.</param>
public sealed record SdfFrame(
    SdfProgram Program,
    bool ProgramChanged,
    IReadOnlyList<SdfViewSnapshot> Views,
    float Time
) {
    // Everything a frame carries is in these fields, so the writer resets and a copy carries all of it by assigning them:
    // a new value goes in the content, the settings or the composition, never in a field of its own beside them.
    private SdfFrameContent m_content = new(Program: Program, ProgramChanged: ProgramChanged, Views: Views, Time: Time);
    private SdfFrameSettings m_settings = new();
    private Composition m_composition;
    // The dressing a residency's dresser adopted onto its own frame; never copied, since the rows are that dresser's.
    private SdfMeshRows? m_meshRows;
    private ISdfPickMap? m_dressedPickMap;
    // The defaults this frame built (Lights, Sky), kept so a writer's frame whose producer supplies none builds each once
    // rather than on every write. The content, not these, carries a default once it is read.
    private SdfLights? m_defaultLights;
    private SdfSky? m_defaultSky;

    /// <summary>Returns the index of a view in <see cref="Views"/>, clamped into the views the frame carries: a reader
    /// that asks for a view past the last (a view whose frame lost a view since) reads the last one.</summary>
    /// <param name="view">The view's index; a negative index reads the first view.</param>
    /// <returns>The clamped index; zero when the frame carries no view.</returns>
    public int ViewIndex(int view) => Math.Clamp(value: view, min: 0, max: Math.Max(val1: 0, val2: (Views.Count - 1)));

    // The geometry and identities the composition publishes beside the program's (Compose, PickMap, ProgramDelta).
    private struct Composition {
        public ISdfPickMap? PickMap;
        public IReadOnlyList<int>? MeshAssetSlots;
        public IReadOnlyList<SdfMeshInstance>? MeshInstances;
        public int? MeshPreviews;
        public IReadOnlyList<SdfMeshTemplateRange>? MeshTemplateRanges;
        public IReadOnlyList<SdfInstanceSpan>? IncidentalInstances;
        public IReadOnlyList<SdfMeshFormRange>? MeshForms;
        public SdfSampledSet? Sampled;
        public GpuRowChanges? MeshCopyChanges;
        public long MeshCopyChangesSerial;
        public SdfProgramDelta? ProgramDelta;
    }

    /// <summary>Gets the frame's per-frame content, which a producer writes whole each frame.</summary>
    public SdfFrameContent Content => m_content;

    /// <summary>Copies the content for a new set of fitted views, which will publish its own demand.</summary>
    public SdfFrameContent WithViews(IReadOnlyList<SdfViewSnapshot> views) => m_content with { Views = views, DisplayDemand = null };

    /// <summary>Returns the demand of this frame's fitted cameras.</summary>
    public SdfDisplayDemand DisplayDemand => m_content.DisplayDemand ?? SdfDisplayDemand.Capture(this, 1, SdfDisplayDemand.Empty);

    /// <summary>Publishes demand after the producer fits the views and before giving the frame to its readers.</summary>
    public SdfDisplayDemand CaptureDisplayDemand(uint height, SdfDisplayDemand previous) =>
        CaptureDisplayDemand(height, previous, arrivals: null);

    internal SdfDisplayDemand CaptureDisplayDemand(uint height, SdfDisplayDemand previous, IReadOnlyList<SdfViewSnapshot>? arrivals) {
        var demand = SdfDisplayDemand.Capture(this, height, previous, arrivals);
        m_content = m_content with { DisplayDemand = demand };
        return demand;
    }

    internal SdfDisplayDemand CaptureDemandIfNeeded(uint height, SdfDisplayDemand previous) =>
        m_content.DisplayDemand ?? CaptureDisplayDemand(height, previous);
    /// <summary>Gets the frame's slow-changing settings, which a producer carries from frame to frame.</summary>
    public SdfFrameSettings Settings {
        get => m_settings;
        init => m_settings = value;
    }

    /// <inheritdoc cref="SdfFrameContent.Program"/>
    public SdfProgram Program {
        get => m_content.Program;
        init => m_content = (m_content with { Program = value });
    }
    /// <inheritdoc cref="SdfFrameContent.ProgramChanged"/>
    public bool ProgramChanged {
        get => m_content.ProgramChanged;
        init => m_content = (m_content with { ProgramChanged = value });
    }
    /// <inheritdoc cref="SdfFrameContent.Views"/>
    public IReadOnlyList<SdfViewSnapshot> Views {
        get => m_content.Views;
        init => m_content = (m_content with { Views = value, DisplayDemand = null });
    }
    /// <summary>Reads a fitted view in place until the frame's producer writes its next frame.</summary>
    /// <param name="index">The view's index in <see cref="Views"/>.</param>
    public ref readonly SdfViewSnapshot ViewAt(int index) {
        var views = m_content.Views;

        if (views is List<SdfViewSnapshot> list) { return ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list)[index]; }
        return ref ((SdfViewSnapshot[])views)[index];
    }
    /// <inheritdoc cref="SdfFrameContent.Time"/>
    public float Time {
        get => m_content.Time;
        init => m_content = (m_content with { Time = value });
    }

    /// <summary>Gets the identity table that resolves this frame's visibility identities. Composition fills the host's
    /// table before publishing the frame; a frame the mesh dresser dressed answers its dressed table, which resolves
    /// retained row addresses to the host's identities. It is CPU-only presentation data and is never uploaded to the
    /// frame block.</summary>
    public ISdfPickMap? PickMap {
        get => (m_dressedPickMap ?? m_composition.PickMap);
        internal set => m_composition.PickMap = value;
    }

    /// <summary>Gets the identity table the host composed, which the dresser extends; a dressed frame keeps it
    /// unchanged.</summary>
    internal ISdfPickMap? HostPickMap => m_composition.PickMap;

    /// <summary>Returns the host's name for a mesh draw of this frame (<see cref="SdfMeshDraw.Identity"/>), as a pick of
    /// it reads: a copied surface's own placement, or the first instance a bake group stands for.</summary>
    /// <param name="identity">The draw's identity.</param>
    /// <returns>The name, or <see langword="null"/> for a draw that stands for no named instance (the world group) or a
    /// host that names none.</returns>
    public string? DrawName(object identity) {
        // A copied surface's host identity names its own placement; the first instance names only the first copy.
        if ((identity is SdfMeshCopySurface { Identity: { } target }) && (HostPickMap?.NameOf(target: target) is { } named)) { return named; }
        var first = DrawInstance(identity: identity);

        return (((first >= 0) && (HostPickMap is { } picks)) ? picks.Name(identity: SdfVisibility.IdentityOf(kind: SdfVisibilityKind.Sdf, source: (uint)(first + 1))) : null);
    }
    // The first program instance a mesh draw's surface stands for: a copied surface's or a bake group's; -1 for none (the
    // world group).
    private static int DrawInstance(object identity) => identity switch {
        SdfMeshCopySurface copy => copy.FirstInstance,
        SdfMeshBakeGroup group => group.FirstInstance,
        _ => -1,
    };

    /// <summary>Adopts the draw rows the mesh dresser retains and the pick map that resolves them, which the dresser owns
    /// and keeps current: the frame references them and the host's inputs stay as they were, so dressing the same frame
    /// again reads them unchanged.</summary>
    /// <param name="rows">The dresser's retained rows.</param>
    /// <param name="picks">The pick map over <paramref name="rows"/>, or <see langword="null"/> when the host composed none.</param>
    internal void AdoptDressing(SdfMeshRows rows, ISdfPickMap? picks) {
        m_meshRows = rows;
        m_dressedPickMap = picks;
    }

    /// <summary>Sets the geometry the composition publishes beside the program's: the baked template slots, the rigid
    /// copies, the sampled-field snapshots and the slot ranges drawn on both sides of a portal. Composition calls it once
    /// for the frame it was dressed into.</summary>
    /// <param name="meshAssetSlots">The baked template slots.</param>
    /// <param name="meshInstances">The copies of local geometry assets.</param>
    /// <param name="meshPreviews">How many of <paramref name="meshInstances"/> are previews.</param>
    /// <param name="meshTemplateRanges">The instance ranges that hold static templates.</param>
    /// <param name="sampled">The snapshots the program's sampled fields hold this frame.</param>
    /// <param name="slotClips">The slot ranges every emitter's stamp pool draws on both sides of a portal.</param>
    /// <param name="copyChanges">The journal of the copies that changed in <paramref name="meshInstances"/>, or
    /// <see langword="null"/> when a consumer must compare the whole list.</param>
    /// <param name="copyChangesSerial">The journal's endpoint captured with <paramref name="meshInstances"/>.</param>
    /// <param name="meshForms">The slots each form of an owner with several forms rides, or <see langword="null"/> for
    /// none.</param>
    /// <param name="formBands">The form bands every emitter's forms sweep this frame, or <see langword="null"/> for
    /// none.</param>
    /// <param name="incidentalInstances">The program instances incidental emitters declared, or <see langword="null"/>
    /// for none.</param>
    internal void Compose(IReadOnlyList<int> meshAssetSlots, IReadOnlyList<SdfMeshInstance> meshInstances, int meshPreviews, IReadOnlyList<SdfMeshTemplateRange> meshTemplateRanges, SdfSampledSet sampled,
        IReadOnlyList<SdfSlotClip> slotClips, GpuRowChanges? copyChanges = null, long copyChangesSerial = 0, IReadOnlyList<SdfMeshFormRange>? meshForms = null,
        IReadOnlyList<SdfFormBand>? formBands = null, IReadOnlyList<SdfInstanceSpan>? incidentalInstances = null) {
        m_composition.MeshAssetSlots = meshAssetSlots;
        m_composition.MeshInstances = meshInstances;
        m_composition.MeshPreviews = meshPreviews;
        m_composition.MeshTemplateRanges = meshTemplateRanges;
        m_composition.IncidentalInstances = incidentalInstances;
        m_composition.MeshForms = meshForms;
        m_composition.Sampled = sampled;
        m_composition.MeshCopyChanges = copyChanges;
        m_composition.MeshCopyChangesSerial = copyChangesSerial;
        m_content = (m_content with { SlotClips = slotClips, FormBands = (formBands ?? []) });
    }
    /// <summary>Gets the producer's journal of the rigid copies that changed in <see cref="MeshInstances"/> (another copy
    /// at an index, the copy at an index moved to another frame slot, or a copy whose <see cref="SdfMeshInstance.Revision"/>
    /// moved), or <see langword="null"/> when a consumer must compare the whole list. A frame whose template slots changed
    /// owes the whole list. Its rows are stable across a change of the copy count: a position it does not name holds the
    /// copy it held, a position the list grows into is named, and a consumer drops the positions past a smaller count by
    /// extent. The list and journal are borrowed together until their producer next rewrites
    /// them, so a consumer reads them while it dresses the frame (<see cref="SdfMeshDresser.Dress"/>), each through its own
    /// <see cref="GpuRowCursor"/>.</summary>
    public GpuRowChanges? MeshCopyChanges => m_composition.MeshCopyChanges;
    /// <summary>Gets the copy journal's endpoint captured with <see cref="MeshInstances"/>.</summary>
    public long MeshCopyChangesSerial => m_composition.MeshCopyChangesSerial;
    /// <summary>Gets the words <see cref="Program"/> differs in from the program built before it, which tables holding
    /// that earlier program upload alone, or <see langword="null"/> when its builder measured none.</summary>
    public SdfProgramDelta? ProgramDelta {
        get => m_composition.ProgramDelta;
        internal set => m_composition.ProgramDelta = value;
    }
    /// <summary>Gets the snapshots <see cref="Program"/>'s sampled fields hold this frame, by handle
    /// (<see cref="SdfProgram.SampledFields"/>): the producer's capture (<see cref="SdfSampledSet.Capture"/>), or the
    /// program's own (<see cref="SdfProgram.Sampled"/>) when it set none. A field publishing new values moves this set and
    /// no program word; the mesh bake reads only its <see cref="SdfSampledSet.Baked"/> part and plans again only the
    /// groups that read a moved field.</summary>
    public SdfSampledSet Sampled {
        get => (m_composition.Sampled ?? Program.Sampled);
        init => m_composition.Sampled = value;
    }
    /// <inheritdoc cref="SdfFrameContent.SlotClips"/>
    public IReadOnlyList<SdfSlotClip> SlotClips {
        get => m_content.SlotClips;
        init => m_content = (m_content with { SlotClips = value });
    }
    /// <inheritdoc cref="SdfFrameContent.FormBands"/>
    public IReadOnlyList<SdfFormBand> FormBands {
        get => m_content.FormBands;
        init => m_content = (m_content with { FormBands = value });
    }
    /// <inheritdoc cref="SdfFrameContent.Particles"/>
    public IReadOnlyList<SdfParticleEmitter> Particles {
        get => m_content.Particles;
        init => m_content = (m_content with { Particles = value });
    }
    /// <inheritdoc cref="SdfFrameContent.Listener"/>
    public System.Numerics.Vector3? Listener {
        get => m_content.Listener;
        init => m_content = (m_content with { Listener = value });
    }
    /// <inheritdoc cref="SdfFrameContent.Shelter"/>
    public SdfListenerShelter? Shelter {
        get => m_content.Shelter;
        init => m_content = (m_content with { Shelter = value });
    }
    /// <inheritdoc cref="SdfFrameContent.ShadeFields"/>
    public IReadOnlyList<SdfShadeField> ShadeFields {
        get => m_content.ShadeFields;
        init => m_content = (m_content with { ShadeFields = value });
    }
    /// <inheritdoc cref="SdfFrameContent.LaneKeys"/>
    public IReadOnlyList<uint> LaneKeys {
        get => m_content.LaneKeys;
        init => m_content = (m_content with { LaneKeys = value });
    }
    /// <inheritdoc cref="SdfFrameContent.DynamicTransforms"/>
    public IReadOnlyList<DynamicTransform> DynamicTransforms {
        get => m_content.DynamicTransforms;
        init => m_content = (m_content with { DynamicTransforms = value });
    }
    /// <inheritdoc cref="SdfFrameContent.MovedTransforms"/>
    public SdfMovedTransforms? MovedTransforms {
        get => m_content.MovedTransforms;
        init => m_content = (m_content with { MovedTransforms = value });
    }
    /// <inheritdoc cref="SdfFrameContent.MovedTransformsSerial"/>
    public long MovedTransformsSerial => m_content.MovedTransformsSerial;
    /// <inheritdoc cref="SdfFrameContent.Volumes"/>
    public IReadOnlyList<SdfVolume> Volumes {
        get => m_content.Volumes;
        init => m_content = (m_content with { Volumes = value });
    }
    /// <inheritdoc cref="SdfFrameContent.VolumeOwners"/>
    public IReadOnlyList<object?> VolumeOwners {
        get => m_content.VolumeOwners;
        init => m_content = (m_content with { VolumeOwners = value });
    }
    /// <inheritdoc cref="SdfFrameContent.MeshDraws"/>
    public IReadOnlyList<SdfMeshDraw> MeshDraws {
        get => m_content.MeshDraws;
        init => m_content = (m_content with { MeshDraws = value });
    }

    /// <summary>The rows the mesh dresser retains and the frame was dressed into; <see langword="null"/> before dressing.
    /// The dresser owns them: the frame references them, and its revision, journal and cause are the rows' own. The host's
    /// input draw list remains in <see cref="MeshDraws"/>.</summary>
    public SdfMeshRows? MeshRows {
        get => m_meshRows;
        init => m_meshRows = value;
    }

    internal SdfMeshDraws DrawRows => new(frame: this);

    /// <summary>Gets the revision of the draws the frame stages: the dressed rows' revision when the frame was dressed,
    /// otherwise <see cref="MeshDrawsRevision"/>.</summary>
    public long DrawRowsRevision => DrawRows.Revision;

    /// <summary>Gets the baked template slots, which draw only through MeshInstances.</summary>
    public IReadOnlyList<int> MeshAssetSlots {
        get => (m_composition.MeshAssetSlots ?? []);
        init => m_composition.MeshAssetSlots = value;
    }
    /// <summary>Gets the instance ranges that hold static templates, which draw only through the copies in
    /// <see cref="MeshInstances"/> that name them.</summary>
    public IReadOnlyList<SdfMeshTemplateRange> MeshTemplateRanges {
        get => (m_composition.MeshTemplateRanges ?? []);
        init => m_composition.MeshTemplateRanges = value;
    }
    internal bool HasMeshBend {
        get {
            var templates = MeshTemplateRanges;
            for (var i = 0; i < templates.Count; i++) {
                if (templates[i].Bend.Distance > 0f) { return true; }
            }
            return false;
        }
    }
    /// <summary>Gets the runs of the program's instances that an incidental emitter declared
    /// (<see cref="ISdfSceneEmitter.Incidental"/>): geometry drawn in the frame's world that its own document does not
    /// place, which the world's far product (<see cref="SdfFarProduct"/>) leaves out. Describes the program the frame
    /// carries.</summary>
    public IReadOnlyList<SdfInstanceSpan> IncidentalInstances {
        get => (m_composition.IncidentalInstances ?? []);
        init => m_composition.IncidentalInstances = value;
    }
    /// <summary>Gets the dynamic slots each form of an owner with several forms rides (a body that can switch looks),
    /// of which the bake draws one an owner and keeps the rest baked and resident (<see cref="SdfMeshFormRange"/>).
    /// Borrowed with the frame until its producer's next capture.</summary>
    public IReadOnlyList<SdfMeshFormRange> MeshForms {
        get => (m_composition.MeshForms ?? []);
        init => m_composition.MeshForms = value;
    }
    /// <summary>Gets the copies of local geometry assets.</summary>
    public IReadOnlyList<SdfMeshInstance> MeshInstances {
        get => (m_composition.MeshInstances ?? []);
        init => m_composition.MeshInstances = value;
    }
    /// <summary>Gets how many of <see cref="MeshInstances"/> are previews (<see cref="SdfMeshInstance.Preview"/>), which a
    /// view discards unless its preview range shows them, or <see langword="null"/> for a frame whose producer did not
    /// count them, which a view reads as holding some.</summary>
    public int? MeshPreviewCount => m_composition.MeshPreviews;

    /// <inheritdoc cref="SdfFrameContent.MeshDrawsRevision"/>
    public long MeshDrawsRevision {
        get => m_content.MeshDrawsRevision;
        init => m_content = (m_content with { MeshDrawsRevision = value });
    }
    /// <inheritdoc cref="SdfFrameContent.MeshDrawChanges"/>
    public GpuRowChanges? MeshDrawChanges {
        get => m_content.MeshDrawChanges;
        init => m_content = (m_content with { MeshDrawChanges = value });
    }
    /// <inheritdoc cref="SdfFrameContent.MeshDrawChangesSerial"/>
    public long MeshDrawChangesSerial {
        get => m_content.MeshDrawChangesSerial;
        init => m_content = (m_content with { MeshDrawChangesSerial = value });
    }
    // A default is written into the content on its first read, so a copy (a writer's, a `with`) carries the object a
    // producer that edits the default edits; a default held only beside the content is left behind by a writer's copy.
    /// <summary>The lit path's lights table, its shadow slots and curvature shading. An omitted table is empty.</summary>
    public SdfLights Lights {
        get {
            if (m_content.Lights is not { } lights) {
                lights = (m_defaultLights ??= new SdfLights());
                m_content = (m_content with { Lights = lights });
            }
            return lights;
        }
        init => m_content = (m_content with { Lights = value });
    }
    /// <summary>The analytic occluders (<see cref="SdfFrameContent.Occluders"/>); an empty table when the producer
    /// supplies none.</summary>
    public SdfOccluders Occluders {
        get => (m_content.Occluders ?? SdfOccluders.Empty);
        init => m_content = (m_content with { Occluders = value });
    }
    /// <summary>The sky: its open layer stack, fog and environment gains.
    /// An omitted sky has no layers and clear air.</summary>
    public SdfSky Sky {
        get {
            if (m_content.Sky is not { } sky) {
                sky = (m_defaultSky ??= new SdfSky());
                m_content = (m_content with { Sky = sky });
            }
            return sky;
        }
        init => m_content = (m_content with { Sky = value });
    }
    /// <inheritdoc cref="SdfFrameContent.Exposure"/>
    public SdfExposure Exposure {
        get => m_content.Exposure;
        init => m_content = (m_content with { Exposure = value });
    }
    /// <inheritdoc cref="SdfFrameContent.SlotRateCodes"/>
    public ReadOnlyMemory<byte> SlotRateCodes {
        get => m_content.SlotRateCodes;
        init => m_content = (m_content with { SlotRateCodes = value });
    }
    /// <inheritdoc cref="SdfFrameContent.ScreenRateCodes"/>
    public ReadOnlyMemory<byte> ScreenRateCodes {
        get => m_content.ScreenRateCodes;
        init => m_content = (m_content with { ScreenRateCodes = value });
    }
    /// <inheritdoc cref="SdfFrameContent.TickLocked"/>
    public bool TickLocked {
        get => m_content.TickLocked;
        init => m_content = (m_content with { TickLocked = value });
    }
    /// <inheritdoc cref="SdfFrameContent.ConvergesLighting"/>
    public bool ConvergesLighting {
        get => m_content.ConvergesLighting;
        init => m_content = (m_content with { ConvergesLighting = value });
    }
    /// <inheritdoc cref="SdfFrameContent.Clock"/>
    public PresentedTick Clock {
        get => m_content.Clock;
        init => m_content = (m_content with { Clock = value });
    }
    /// <inheritdoc cref="SdfFrameContent.WorldLanes"/>
    public System.Numerics.Vector4 WorldLanes {
        get => m_content.WorldLanes;
        init => m_content = (m_content with { WorldLanes = value });
    }

    /// <inheritdoc cref="SdfFrameSettings.DiagnosticSource"/>
    public object? DiagnosticSource {
        get => m_settings.DiagnosticSource;
        init => m_settings = (m_settings with { DiagnosticSource = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.FarDistance"/>
    public float FarDistance {
        get => m_settings.FarDistance;
        init => m_settings = (m_settings with { FarDistance = value });
    }
    /// <summary>Gets the far distance, in world units, the world's bake is planned at: the settings'
    /// <see cref="SdfFrameSettings.PlanDistance"/>, or <see cref="FarDistance"/> where they state none.</summary>
    public float PlanDistance => (m_settings.PlanDistance ?? m_settings.FarDistance);
    /// <inheritdoc cref="SdfFrameSettings.ShadowCoverage"/>
    public SdfShadowCoverage ShadowCoverage {
        get => m_settings.ShadowCoverage;
        init => m_settings = (m_settings with { ShadowCoverage = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.DistantShadows"/>
    public SdfDistantShadows DistantShadows {
        get => m_settings.DistantShadows;
        init => m_settings = (m_settings with { DistantShadows = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.ShadowTexels"/>
    public int ShadowTexels {
        get => m_settings.ShadowTexels;
        init => m_settings = (m_settings with { ShadowTexels = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.FarShadows"/>
    public SdfFarShadows FarShadows {
        get => m_settings.FarShadows;
        init => m_settings = (m_settings with { FarShadows = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.Tone"/>
    public SdfToneCurve Tone {
        get => m_settings.Tone;
        init => m_settings = (m_settings with { Tone = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.Styled"/>
    public SdfShadeStyle Styled {
        get => m_settings.Styled;
        init => m_settings = (m_settings with { Styled = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.ShadePrograms"/>
    public bool ShadePrograms {
        get => m_settings.ShadePrograms;
        init => m_settings = (m_settings with { ShadePrograms = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.ShadeDefault"/>
    public SdfShadeProgram? ShadeDefault {
        get => m_settings.ShadeDefault;
        init => m_settings = (m_settings with { ShadeDefault = value });
    }
    /// <summary>All programs the frame's shading jobs may invoke: the palette's, the default, each program a view of the
    /// frame binds its materials to (<see cref="ShadeBindingsOf"/>), and each live particle emitter's
    /// (<see cref="SdfParticleEmitter.Program"/>).</summary>
    public IEnumerable<SdfShadeProgram> ShadingPrograms {
        get {
            var programs = ((ShadeDefault is { } fallback)
                ? Program.Appearance.ShadingPrograms.Append(element: fallback) : Program.Appearance.ShadingPrograms);

            for (var view = 0; (view < Views.Count); view++) {
                if (ShadeBindingsOf(view: view) is { } bindings) { programs = programs.Concat(second: bindings.Programs); }
            }

            return programs.Concat(second: ParticlePrograms);
        }
    }
    /// <summary>The programs the frame's live particle emitters shade their particles with, in emitter order, each once.</summary>
    public IEnumerable<SdfShadeProgram> ParticlePrograms =>
        Particles.Where(predicate: static emitter => emitter.IsLive).Select(selector: static emitter => emitter.Program).OfType<SdfShadeProgram>().Distinct();
    /// <summary>Returns whether the frame's live emitters shade with exactly the programs <paramref name="held"/> lists, in
    /// the order and once each as <see cref="ParticlePrograms"/> lists them, reading them without allocating, for a
    /// reader that keeps what it last derived from them.</summary>
    /// <param name="held">The programs the reader last took.</param>
    /// <returns><see langword="true"/> when they stand.</returns>
    public bool ParticleProgramsStand(SdfShadeProgram[] held) {
        ArgumentNullException.ThrowIfNull(argument: held);
        var particles = Particles;
        var seen = 0;

        for (var index = 0; (index < particles.Count); index++) {
            if (!particles[index].IsLive || (particles[index].Program is not { } program)) { continue; }
            if (Array.IndexOf(array: held, value: program, startIndex: 0, count: seen) >= 0) { continue; }
            if ((seen >= held.Length) || !ReferenceEquals(objA: held[seen], objB: program)) { return false; }
            seen++;
        }
        return (seen == held.Length);
    }
    /// <summary>Returns the program each material wears in a view that carries its own (<see cref="SdfViewSnapshot.Shade"/>),
    /// or <see langword="null"/> for a view whose materials wear their own, and for every view while the frame shades
    /// without programs (<see cref="ShadePrograms"/>).</summary>
    /// <param name="view">The view's index in <see cref="Views"/>; one past the views reads as none.</param>
    /// <returns>The bindings, or <see langword="null"/>.</returns>
    public SdfViewShade.Bindings? ShadeBindingsOf(int view) =>
        ((ShadePrograms && ((uint)view < (uint)Views.Count) && (Views[view].Shade is { } shade)) ? shade.BindingsOf(appearance: Program.Appearance, fallback: ShadeDefault) : null);
    /// <summary>Returns each view's bindings (<see cref="ShadeBindingsOf"/>), in view order, as a new array a consumer
    /// holds to tell when they change (<see cref="ShadeBindingsStand"/>).</summary>
    /// <returns>The bindings, one a view.</returns>
    public SdfViewShade.Bindings?[] ShadeBindings() {
        var bindings = new SdfViewShade.Bindings?[Views.Count];

        for (var view = 0; (view < bindings.Length); view++) { bindings[view] = ShadeBindingsOf(view: view); }

        return bindings;
    }
    /// <summary>Returns whether every view binds, by reference, what a consumer held for it (<see cref="ShadeBindings"/>),
    /// with no view added or gone.</summary>
    /// <param name="held">The bindings the consumer holds, one a view.</param>
    /// <returns><see langword="true"/> when every view's bindings stand.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="held"/> is <see langword="null"/>.</exception>
    public bool ShadeBindingsStand(IReadOnlyList<SdfViewShade.Bindings?> held) {
        ArgumentNullException.ThrowIfNull(argument: held);
        if (held.Count != Views.Count) { return false; }
        for (var view = 0; (view < held.Count); view++) {
            if (!ReferenceEquals(objA: held[view], objB: ShadeBindingsOf(view: view))) { return false; }
        }

        return true;
    }
    /// <inheritdoc cref="SdfFrameSettings.ShadeDeclared"/>
    public IReadOnlyList<SdfShadeProgram> ShadeDeclared {
        get => m_settings.ShadeDeclared;
        init => m_settings = (m_settings with { ShadeDeclared = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.MeshCull"/>
    public SdfMeshCullLevel MeshCull {
        get => m_settings.MeshCull;
        init => m_settings = (m_settings with { MeshCull = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.MeshDetail"/>
    public SdfMeshDetailLevel MeshDetail {
        get => m_settings.MeshDetail;
        init => m_settings = (m_settings with { MeshDetail = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.UpdateRates"/>
    public SdfUpdateRates UpdateRates {
        get => m_settings.UpdateRates;
        init => m_settings = (m_settings with { UpdateRates = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.RateCounts"/>
    public WorkCounterSet? RateCounts {
        get => m_settings.RateCounts;
        init => m_settings = (m_settings with { RateCounts = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.RateIntervals"/>
    public SdfUpdateRateIntervals? RateIntervals {
        get => m_settings.RateIntervals;
        init => m_settings = (m_settings with { RateIntervals = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.EnableCadenceGate"/>
    public bool EnableCadenceGate {
        get => m_settings.EnableCadenceGate;
        init => m_settings = (m_settings with { EnableCadenceGate = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.IndirectTier"/>
    public SdfIndirectTier IndirectTier {
        get => m_settings.IndirectTier;
        init => m_settings = (m_settings with { IndirectTier = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.RayQueries"/>
    public bool RayQueries {
        get => m_settings.RayQueries;
        init => m_settings = (m_settings with { RayQueries = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.AwaitedWorkShare"/>
    public float AwaitedWorkShare {
        get => m_settings.AwaitedWorkShare;
        init => m_settings = (m_settings with { AwaitedWorkShare = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.IndirectSources"/>
    public SdfIndirectSources IndirectSources {
        get => m_settings.IndirectSources;
        init => m_settings = (m_settings with { IndirectSources = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.IndirectGains"/>
    public SdfIndirectGains IndirectGains {
        get => m_settings.IndirectGains;
        init => m_settings = (m_settings with { IndirectGains = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.IndirectBounces"/>
    public int? IndirectBounces {
        get => m_settings.IndirectBounces;
        init => m_settings = (m_settings with { IndirectBounces = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.IndirectBudget"/>
    public SdfIndirectBudget IndirectBudget {
        get => m_settings.IndirectBudget;
        init => m_settings = (m_settings with { IndirectBudget = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.IndirectLevels"/>
    public int IndirectLevels {
        // An approaching seat needs the destination's complete probe volume even
        // when the present window only reads its coarsest levels.
        get => m_content.DisplayDemand is { HasArrival: true } ? 0 : m_settings.IndirectLevels;
        init => m_settings = (m_settings with { IndirectLevels = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.DisplayAreaShare"/>
    public float DisplayAreaShare {
        get => m_settings.DisplayAreaShare;
        init => m_settings = (m_settings with { DisplayAreaShare = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.IndirectLightingGrid"/>
    public SdfIndirectLightingGrid IndirectLightingGrid {
        get => m_settings.IndirectLightingGrid;
        init => m_settings = (m_settings with { IndirectLightingGrid = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.IndirectWindow"/>
    public SdfIndirectWindow IndirectWindow {
        get => m_settings.IndirectWindow;
        init => m_settings = (m_settings with { IndirectWindow = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.IndirectApply"/>
    public SdfIndirectApplication IndirectApply {
        get => m_settings.IndirectApply;
        init => m_settings = (m_settings with { IndirectApply = value });
    }
    /// <inheritdoc cref="SdfFrameSettings.Parking"/>
    public SdfResidencyParking? Parking {
        get => m_settings.Parking;
        init => m_settings = (m_settings with { Parking = value });
    }

    /// <summary>The default far distance, 8192 world units (the largest representable precision range), which an unauthored <c>render.farDistance</c> resolves to.</summary>
    public const float DefaultFarDistance = 8192f;

    /// <summary>
    /// Owns one frame and is the one door that changes it after construction: a producer that captures every frame keeps a
    /// writer and writes its frame again for each capture, so capturing allocates nothing. Only the writer's holder can
    /// change the frame, so a consumer handed it cannot; what a consumer must keep past the producer's next write it copies
    /// into a frame its own writer owns (<see cref="CopyFrom(SdfFrame)"/>). The frame is created by the first write. Not
    /// thread-safe: the producer writes on the thread that captures, while no consumer reads the frame.
    /// </summary>
    public sealed class Writer {
        private SdfFrame? m_frame;
        // The program the written frame carries, under the writer's claim (SdfProgram.Exchange), so a frame kept past its
        // source's next build (a residency's capture, a frozen settled frame) keeps its program's storage readable.
        private SdfProgram? m_program;

        /// <summary>Gets the frame, or <see langword="null"/> before the first write.</summary>
        public SdfFrame? Frame => m_frame;

        /// <summary>Releases the writer's claim on the program its frame carries, for an owner that writes no frame again:
        /// the frame keeps naming the program, whose storage the last claim frees, so nothing reads the frame's program
        /// afterward. A later write claims its own program again.</summary>
        public void Release() => SdfProgram.Exchange(held: ref m_program, next: null);

        /// <summary>Writes a frame of the producer's own: this content and these settings, and no composition or
        /// dressing.</summary>
        /// <param name="content">The frame's content.</param>
        /// <param name="settings">The frame's settings.</param>
        /// <returns>The written frame, the same object on every write.</returns>
        public SdfFrame Write(in SdfFrameContent content, in SdfFrameSettings settings) {
            var frame = Open(content: in content);

            frame.m_settings = settings;
            frame.m_composition = default;

            return frame;
        }
        /// <summary>Replaces the written frame's settings alone, keeping its content and composition.</summary>
        /// <param name="settings">The frame's settings.</param>
        /// <returns>The written frame.</returns>
        /// <exception cref="InvalidOperationException">Nothing has been written yet.</exception>
        public SdfFrame Write(in SdfFrameSettings settings) {
            var frame = (m_frame ?? throw new InvalidOperationException(message: "A frame's settings are replaced only after its first write."));

            frame.m_settings = settings;

            return frame;
        }
        /// <summary>Writes a copy of another frame: its content, settings and composition, and none of its dressing,
        /// which belongs to the dresser that dressed it.</summary>
        /// <param name="source">The frame to copy, which may be this writer's own.</param>
        /// <returns>The written frame.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
        public SdfFrame CopyFrom(SdfFrame source) {
            ArgumentNullException.ThrowIfNull(argument: source);

            return CopyFrom(content: in source.m_content, source: source);
        }
        /// <summary>Writes a copy of another frame's settings and composition with other content, and none of its
        /// dressing.</summary>
        /// <param name="source">The frame whose settings and composition are copied, which may be this writer's own.</param>
        /// <param name="content">The written frame's content.</param>
        /// <returns>The written frame.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
        public SdfFrame CopyFrom(SdfFrame source, in SdfFrameContent content) {
            ArgumentNullException.ThrowIfNull(argument: source);

            // Read before the open: the source may be this writer's frame.
            var settings = source.m_settings;
            var composition = source.m_composition;
            var frame = Open(content: in content);

            frame.m_settings = settings;
            frame.m_composition = composition;

            return frame;
        }
        // The one door the written frame's content changes through, so its program is claimed before the one it replaces
        // is let go.
        private SdfFrame Open(in SdfFrameContent content) {
            SdfProgram.Exchange(held: ref m_program, next: content.Program);
            if (m_frame is not { } frame) {
                frame = new SdfFrame(Program: content.Program, ProgramChanged: content.ProgramChanged, Time: content.Time, Views: content.Views);
                m_frame = frame;
            }
            frame.m_content = content;
            frame.m_meshRows = null;
            frame.m_dressedPickMap = null;

            return frame;
        }
    }
}
