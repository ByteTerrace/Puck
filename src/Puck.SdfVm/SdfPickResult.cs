using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>A completed presentation-only pick of one rendered pixel. The program and mesh revision identify the
/// rendered source; the captured immutable map keeps delayed identity lookup independent of later scene changes.</summary>
/// <param name="Request">The request identity.</param>
/// <param name="X">The sampled pixel column: the coordinate this answer belongs to, whatever the pointer did since.</param>
/// <param name="Y">The sampled pixel row.</param>
/// <param name="Width">The rendered width.</param>
/// <param name="Height">The rendered height.</param>
/// <param name="Identity">The visibility identity, packed as <see cref="SdfVisibility"/> states; zero for the sky.</param>
/// <param name="Distance">The ray parameter along the normalized camera ray.</param>
/// <param name="Material">The winning material index.</param>
/// <param name="Program">The program rendered by this request.</param>
/// <param name="MeshRevision">The mesh draw revision rendered by this request.</param>
/// <param name="Map">The immutable host identity table captured with the frame.</param>
public readonly record struct SdfPickResult(long Request, uint X, uint Y, uint Width, uint Height, uint Identity, float Distance, int Material, SdfProgram Program, long MeshRevision, ISdfPickMap? Map = null) {
    /// <summary>The table and identity revision actually rendered by the mesh target.</summary>
    public SdfMeshRowStamp RowStamp { get; init; }
    /// <summary>Gets the host identity from the table captured by this request.</summary>
    public object? Target => (RowIdentityStands ? Map?.Resolve(identity: Identity) : null);
    /// <summary>Gets the host material name captured beside the rendered program, or <see langword="null"/> when the
    /// host names none; a reader that names a pick every frame writes it with <see cref="TryWriteMaterialName"/>.</summary>
    public string? MaterialName {
        get {
            Span<char> name = stackalloc char[MaterialNameCapacity];

            return (TryWriteMaterialName(destination: name, written: out var written) ? new string(value: name[..written]) : null);
        }
    }
    /// <summary>The most characters <see cref="MaterialName"/> reads of a host's material name.</summary>
    public const int MaterialNameCapacity = 512;

    /// <summary>Writes the host material name captured beside the rendered program into a caller's buffer.</summary>
    /// <param name="destination">The buffer the name is written to.</param>
    /// <param name="written">The characters written, zero when this returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> when the host names no material here or the name does not fit.</returns>
    public bool TryWriteMaterialName(Span<char> destination, out int written) {
        written = 0;

        return (RowIdentityStands && (Map?.TryWriteMaterialName(identity: Identity, material: Material, destination: destination, written: out written) == true));
    }

    private bool RowIdentityStands => ((Kind != SdfVisibilityKind.Mesh) || (RowStamp.Rows is null) || RowStamp.Rows.IdentityStands(((int)Source), RowStamp.Revision));

    /// <summary>Gets the hit kind.</summary>
    public SdfVisibilityKind Kind => SdfVisibility.KindOf(identity: Identity);
    /// <summary>Gets the source: the mesh draw ordinal of a hit.</summary>
    public uint Source => SdfVisibility.SourceOf(identity: Identity);
    /// <summary>Gets whether the pixel hits geometry.</summary>
    public bool Hit => (Kind != SdfVisibilityKind.Background);
    /// <summary>Gets the camera and ray sample captured by an inspector request, or null for an ordinary identity pick.</summary>
    public SdfReprojectionView? Sample { get; init; }
    /// <summary>Gets the frame's bounded volumes posed as it drew them, captured with <see cref="Sample"/>, or null for an
    /// ordinary identity pick.</summary>
    public IReadOnlyList<SdfPickVolumeBox>? VolumeBoxes { get; init; }
    /// <summary>Gets the bounded volumes the captured ray enters before the opaque hit, nearest first
    /// (<see cref="SdfPickVolumes.Crossed"/>); empty for an ordinary identity pick.</summary>
    public SdfPickVolume[] Volumes => SdfPickVolumes.Crossed(result: in this);
    /// <summary>Gets the captured camera cut revision, used to discard answers from a superseded view epoch.</summary>
    public long CutRevision { get; init; }
    /// <summary>Gets the rendered unit surface normal, or zero when no normal was requested or the pixel missed.</summary>
    public Vector3 Normal { get; init; }
    /// <summary>Gets the hit point reconstructed from the captured ray, never a later camera; null for a miss or an
    /// ordinary identity pick.</summary>
    public Vector3? Point => ((Hit && (Ray is { } ray)) ? (ray.Origin + (ray.Direction * Distance)) : null);
    /// <summary>Gets the captured ray through the sampled pixel, hit or miss: its origin and unit direction, along which
    /// <see cref="Distance"/> is measured; null for an ordinary identity pick, which captures no camera.</summary>
    public (Vector3 Origin, Vector3 Direction)? Ray {
        get {
            if (Sample is not { } sample) { return null; }
            var camera = sample.Camera;
            // The march's ray through the pixel centre, shifted by the frame's sub-pixel jitter as ViewProjection.Create
            // shifts it (ViewProjection.RayParameter reads the same sum).
            var ndc = (ViewProjection.NdcOf(uv: new Vector2(x: ((X + 0.5f) / Width), y: ((Y + 0.5f) / Height))) +
                new Vector2(x: ((2 * sample.Jitter.X) / sample.Width), y: ((-2 * sample.Jitter.Y) / sample.Height)));

            return (camera.Position, Vector3.Normalize(value: camera.RayThrough(ndc: ndc)));
        }
    }
}
