using System.Numerics;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>A half-open range of ordinary local program instances shared by static mesh copies.</summary>
/// <param name="FirstInstance">The first program instance ordinal.</param>
/// <param name="InstanceCount">The number of program instances in the template.</param>
public readonly record struct SdfMeshTemplateRange(int FirstInstance, int InstanceCount) {
    /// <summary>Gets the presentation bend shared by the template's placed copies.</summary>
    public SdfMeshBend Bend { get; init; }
}

/// <summary>The lateral bend of a placed mesh template, in its root's local units.</summary>
/// <param name="Material">The absolute program material index supplying the world-space flow.</param>
/// <param name="Height">The local height above the root at full bend weight.</param>
/// <param name="Distance">The upper bound on lateral displacement. Zero leaves the mesh rigid.</param>
public readonly record struct SdfMeshBend(int Material, float Height, float Distance);
/// <summary>
/// How a view thins a placed copy by its distance from the view (<c>sdfMeshThinScale</c>): within <see cref="Near"/> the
/// copy stands at its own size, beyond <see cref="Far"/> it is not drawn, and between them it stands while its
/// <see cref="Rank"/> is below the share of the band still ahead of it, shrinking to nothing over the last
/// <see cref="Shrink"/> of that margin. Presentation only: a view draws the share; the world (its contact, lighting and
/// shadows) holds the copy whole.
/// </summary>
/// <param name="Rank">The copy's thinning rank, in <c>[0, 1)</c>: a lower rank stands farther out. A scatter copy's is its
/// sample's rank as a share of the density that kept it, so a band thins a sparse region as it thins a dense one.</param>
/// <param name="Near">The distance, in metres, the band starts at; at least zero.</param>
/// <param name="Far">The distance, in metres, the band ends at; greater than <paramref name="Near"/> for a thinned copy,
/// and zero, the default, for one every view draws whole.</param>
/// <param name="Shrink">The share of a copy's margin, in <c>[0, 1]</c>, it shrinks to nothing over before its rank drops
/// it; zero keeps its size until then.</param>
public readonly record struct SdfMeshThin(float Rank, float Near, float Far, float Shrink) {
    /// <summary>Gets whether a view thins the copy: its band has width.</summary>
    public bool Thins => (Far > Near);
}
/// <summary>A half-open run of a composed program's instances that one emitter declared
/// (<see cref="SdfFrame.IncidentalInstances"/>).</summary>
/// <param name="FirstInstance">The first program instance ordinal.</param>
/// <param name="InstanceCount">The number of program instances in the run.</param>
public readonly record struct SdfInstanceSpan(int FirstInstance, int InstanceCount) {
    /// <summary>Returns whether the run holds a program instance.</summary>
    /// <param name="instance">The program instance ordinal.</param>
    /// <returns><see langword="true"/> when <paramref name="instance"/> lies in the run.</returns>
    public bool Holds(int instance) => (((uint)(instance - FirstInstance)) < ((uint)InstanceCount));
}
/// <summary>A copy of one local baked geometry asset: a row its producer keeps for as long as the copy lives and rewrites
/// in place when anything about the copy changes (<see cref="Update"/>), so a moving body's pose allocates nothing. Its
/// pose and host identity never enter the field program. A consumer that remembers a copy remembers its
/// <see cref="Revision"/> beside the reference: the same row at another revision is a changed copy. A moving copy's pose
/// reaches its draws through its frame slot's row alone (<see cref="SdfMeshDraw.PlacedBySlot"/>), so it moves no
/// revision.</summary>
/// <param name="AssetSlot">The local template's dynamic slot in the program.</param>
/// <param name="Identity">The host's picking identity for this copy.</param>
/// <param name="Transform">The copy's root pose.</param>
/// <param name="Scale">The uniform size of the copy.</param>
/// <param name="IsDynamic">Whether the surface can move or deform; fixed copies may enter static irradiance geometry.</param>
public sealed class SdfMeshInstance(int AssetSlot, object Identity, DynamicTransform Transform, float Scale, bool IsDynamic) {
    private int m_assetSlot = AssetSlot;
    private object m_identity = Identity;
    private DynamicTransform m_transform = Transform;
    private float m_scale = Scale;
    // The root matrix at m_transform and m_scale, composed whenever either is written, so its readers (the dresser's
    // draws, the bake's demand reading of a shared geometry's copies) never compose two products and a rotation again.
    private Matrix4x4 m_matrix = Transform.ToMatrix(scale: Scale);
    private bool m_isDynamic = IsDynamic;

    private object? m_motionIdentity;
    private SdfMeshTemplateRange? m_templateRange;
    private byte m_audience;
    private SdfMeshThin m_thin;

    private bool m_usesRootMaterialFrame = true;
    private IReadOnlyList<int> m_otherAssetSlots = [];

    private SdfMesh? m_mesh;
    private int m_material;
    private int m_materialOffset;
    private SdfSlotClip? m_clip;

    /// <summary>Gets the count of rewrites that changed what the copy's draws hold, zero for one never rewritten: every
    /// change but a dynamic copy's <see cref="Transform"/>, which its frame slot's row carries to its draws. A consumer
    /// that compares a copy by reference compares this too, and reads a dynamic copy's pose from its slot's row.</summary>
    public long Revision { get; private set; }
    /// <summary>Gets the local template's dynamic slot in the program.</summary>
    public int AssetSlot { get => m_assetSlot; init => m_assetSlot = value; }
    /// <summary>Gets the host's picking identity for this copy.</summary>
    public object Identity { get => m_identity; init => m_identity = value; }
    /// <summary>Gets the copy's root pose.</summary>
    public DynamicTransform Transform {
        get => m_transform;
        init {
            m_transform = value;
            m_matrix = value.ToMatrix(scale: m_scale);
        }
    }
    /// <summary>Gets the uniform size of the copy.</summary>
    public float Scale {
        get => m_scale;
        init {
            m_scale = value;
            m_matrix = m_transform.ToMatrix(scale: value);
        }
    }
    /// <summary>Gets whether the surface can move or deform; fixed copies may enter static irradiance geometry.</summary>
    public bool IsDynamic { get => m_isDynamic; init => m_isDynamic = value; }
    /// <summary>Gets the host's motion-history identity, stable through continuous motion and changed on a pose cut.
    /// Falls back to <see cref="Identity"/> when absent.</summary>
    public object? MotionIdentity { get => m_motionIdentity; init => m_motionIdentity = value; }
    /// <summary>Gets the ordinary static instance range that supplies local geometry, or null to use
    /// <see cref="AssetSlot"/> and <see cref="OtherAssetSlots"/>. The asset slot is ignored for a range template.</summary>
    public SdfMeshTemplateRange? TemplateRange { get => m_templateRange; init => m_templateRange = value; }
    /// <summary>Gets the draw tag every draw of the copy carries (<see cref="SdfMeshAudience"/>): which views of the
    /// residency may draw it. Neutral, the default, for every view.</summary>
    public byte Audience { get => m_audience; init => m_audience = value; }
    /// <summary>Gets how a view thins the copy by its distance (<see cref="SdfMeshThin"/>), which every draw of the copy
    /// carries; the default thins none.</summary>
    public SdfMeshThin Thin { get => m_thin; init => m_thin = value; }
    /// <summary>Gets whether the copy is incidental to the world its residency draws: drawn there, but not something the
    /// world's own document places where it stands. A scatter cell's copy is incidental (it is streamed around the views
    /// that stand in the world, so which copies a frame holds depends on where its viewers stand), and so is a
    /// neighbour's copy projected across a seam (<see cref="ISdfSceneEmitter.Incidental"/>). A world's far product
    /// (<see cref="SdfFarProduct"/>) leaves every incidental copy out: it is named by the world's own document alone, a
    /// far viewer stands beyond any stream's reach, and a neighbour shows its own product.</summary>
    public bool Incidental { get; init; }
    /// <summary>Gets whether the copy is a preview: something one seat is about to place, which no world holds. Only a
    /// view whose preview range (<see cref="SdfViewSnapshot.Preview"/>) holds the copy's <see cref="FrameSlot"/> draws
    /// it, at that view's opacity and tint; it casts no shadow, and no other view, mirror or portal shows it. A preview
    /// copy is dynamic (<see cref="IsDynamic"/>).</summary>
    public bool Preview { get; init; }
    /// <summary>Gets whether material layers use the copy root rather than the world frame. Geometry and static
    /// lighting membership are independent of this material-coordinate choice.</summary>
    public bool UsesRootMaterialFrame { get => m_usesRootMaterialFrame; init => m_usesRootMaterialFrame = value; }
    /// <summary>Gets additional local surfaces of the asset, such as its separate glass bake.</summary>
    public IReadOnlyList<int> OtherAssetSlots { get => m_otherAssetSlots; init => m_otherAssetSlots = value; }
    /// <summary>Gets optional authored triangle geometry, shared by all copies.</summary>
    public SdfMesh? Mesh { get => m_mesh; init => m_mesh = value; }
    /// <summary>Gets the authored mesh's shared program material.</summary>
    public int Material { get => m_material; init => m_material = value; }
    /// <summary>Gets or initializes the non-negative palette offset added to this instance's surface materials without re-baking geometry.</summary>
    public int MaterialOffset { get => m_materialOffset; init => m_materialOffset = value; }
    /// <summary>Gets the portal plane the copy straddles, before its frame slot is assigned.</summary>
    public SdfSlotClip? Clip { get => m_clip; init => m_clip = value; }
    /// <summary>Gets the frame's root slot, assigned after the program's articulated slots.</summary>
    public int FrameSlot { get; internal set; }
    // The copy's index in the composition's copies (SdfFrame.MeshInstances), which it keeps for as long as any roster holds
    // it; the composition's (SdfCompositionFrameSource.SeatCopies), which trusts it only where its copies still hold this
    // copy there, and which marks a copy joining while it places the joiners with a value below -1. -1 before any
    // composition seats it and once it leaves. A copy is seated by one composition.
    internal int Seat { get; set; } = -1;
    /// <summary>Gets the copy's root matrix at its current <see cref="Transform"/>.</summary>
    public Matrix4x4 Matrix => m_matrix;

    /// <summary>Rewrites the copy in place, moving <see cref="Revision"/> when any value differs from the one it holds;
    /// the frame-assigned <see cref="FrameSlot"/> is not the producer's and stays. The producer calls it on the frame
    /// thread, while no consumer reads the copy.</summary>
    /// <param name="assetSlot">The local template's dynamic slot in the program.</param>
    /// <param name="identity">The host's picking identity for this copy.</param>
    /// <param name="motionIdentity">The host's motion-history identity, or <see langword="null"/> to fall back to
    /// <paramref name="identity"/>.</param>
    /// <param name="transform">The copy's root pose.</param>
    /// <param name="scale">The uniform size of the copy.</param>
    /// <param name="isDynamic">Whether the surface can move or deform.</param>
    /// <param name="clip">The portal plane the copy straddles, or <see langword="null"/>.</param>
    /// <param name="mesh">The authored triangle geometry, or <see langword="null"/>; compared by reference.</param>
    /// <param name="material">The authored mesh's shared program material.</param>
    /// <param name="otherAssetSlots">The asset's additional local surfaces, compared by value and kept by reference.</param>
    /// <param name="usesRootMaterialFrame">Whether material layers use the copy root rather than the world frame.</param>
    /// <param name="templateRange">The static instance range that supplies local geometry, or <see langword="null"/>.</param>
    /// <param name="audience">The draw tag every draw of the copy carries (<see cref="SdfMeshAudience"/>).</param>
    /// <param name="materialOffset">The non-negative palette offset added to this instance's surface materials.</param>
    /// <param name="thin">How a view thins the copy by its distance; the default thins none.</param>
    /// <returns>Whether the copy changed, its pose included.</returns>
    public bool Update(int assetSlot, object identity, object? motionIdentity, DynamicTransform transform, float scale, bool isDynamic, SdfSlotClip? clip, SdfMesh? mesh, int material, IReadOnlyList<int> otherAssetSlots, bool usesRootMaterialFrame = true, SdfMeshTemplateRange? templateRange = null, byte audience = SdfMeshAudience.Neutral, int materialOffset = 0, SdfMeshThin thin = default) {
        var moved = (m_transform != transform);

        if (Holds(assetSlot: assetSlot, audience: audience, clip: clip, identity: identity, isDynamic: isDynamic, material: material, materialOffset: materialOffset, mesh: mesh, motionIdentity: motionIdentity, otherAssetSlots: otherAssetSlots, scale: scale, templateRange: templateRange, usesRootMaterialFrame: usesRootMaterialFrame) && (m_thin == thin)) {
            if (!moved) { return false; }
            m_transform = transform;
            m_matrix = transform.ToMatrix(scale: scale);
            if (!isDynamic) { Revision++; }
            return true;
        }
        m_assetSlot = assetSlot;
        m_identity = identity;
        m_motionIdentity = motionIdentity;
        m_transform = transform;
        m_scale = scale;
        m_isDynamic = isDynamic;
        m_clip = clip;
        m_mesh = mesh;
        m_material = material;
        m_materialOffset = materialOffset;
        m_otherAssetSlots = otherAssetSlots;
        m_usesRootMaterialFrame = usesRootMaterialFrame;
        m_templateRange = templateRange;
        m_audience = audience;
        m_thin = thin;
        m_matrix = transform.ToMatrix(scale: scale);
        Revision++;
        return true;
    }

    private bool Holds(int assetSlot, object identity, object? motionIdentity, float scale, bool isDynamic, SdfSlotClip? clip, SdfMesh? mesh, int material, IReadOnlyList<int> otherAssetSlots, bool usesRootMaterialFrame, SdfMeshTemplateRange? templateRange, byte audience, int materialOffset) {
        if ((AssetSlot != assetSlot) || !Equals(objA: Identity, objB: identity) || !Equals(objA: MotionIdentity, objB: motionIdentity) || (Scale != scale) || (IsDynamic != isDynamic) || (Clip != clip) || !ReferenceEquals(objA: Mesh, objB: mesh) || (Material != material) || (MaterialOffset != materialOffset) || (OtherAssetSlots.Count != otherAssetSlots.Count) || (UsesRootMaterialFrame != usesRootMaterialFrame) || (TemplateRange != templateRange) || (Audience != audience)) { return false; }
        for (var index = 0; (index < OtherAssetSlots.Count); index++) {
            if (OtherAssetSlots[index] != otherAssetSlots[index]) { return false; }
        }
        return true;
    }
}
