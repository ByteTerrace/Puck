using System.Numerics;
using Puck.Shaders;
using static Puck.Shaders.ShaderParameterWriter;

namespace Puck.SdfVm;

public static partial class SdfFrameBlock {
    /// <summary>Writes the lighting this view may sample. A settled product reads neither the live world's
    /// shadow layers nor its irradiance volume, even when its coarsest level is all that remains.</summary>
    /// <param name="block">The pass block.</param>
    /// <param name="view">The selected view in the frame.</param>
    /// <param name="volume">The residency's published light volume.</param>
    /// <param name="cascades">The view's shared shadow cameras.</param>
    public static void WriteSceneLighting(Span<byte> block, in SdfViewSnapshot view, in SdfMeshIrradianceParameters volume, in SdfMeshShadowCascades cascades) {
        if (view.FarOverlay is null) {
            WriteMeshIrradiance(block, in volume);
            WriteMeshShadows(block, in cascades);
        } else {
            WriteMeshIrradiance(block, default);
            WriteMeshShadows(block, default);
        }
    }

    private static readonly int MeshShadowCascadesOffset = Offset(member: SdfWorldPackage.MeshShadowCascades);
    private static readonly int MeshShadowCountOffset = Offset(member: SdfWorldPackage.MeshShadowCount);
    private static readonly int MeshShadowParametersOffset = Offset(member: SdfWorldPackage.MeshShadowParameters);
    private static readonly int MeshShadowTexelsOffset = Offset(member: SdfWorldPackage.MeshShadowTexels);
    private static readonly int MeshShadowSlopesOffset = Offset(member: SdfWorldPackage.MeshShadowSlopes);
    private static readonly int MeshShadowRolesOffset = Offset(member: SdfWorldPackage.MeshShadowRoles);
    private static readonly int MeshShadowCoverCameraOffset = Offset(member: SdfWorldPackage.MeshShadowCoverCamera);
    private static readonly int MeshShadowCoverTexelsOffset = Offset(member: SdfWorldPackage.MeshShadowCoverTexels);
    /// <summary>Writes the cascade set its readers read: the light entries' cameras, roles, slopes and texels, and the
    /// cover entry's camera and texels. An entry the set does not hold (<see cref="SdfMeshShadowCascades.Holds"/>) carries
    /// no role, so no receiver reads it, and a cover it does not hold carries no texels, so every reader finds every point
    /// open.</summary>
    /// <param name="block">The pass block <see cref="Write"/> filled.</param>
    /// <param name="cascades">The view's cascade set.</param>
    public static void WriteMeshShadows(Span<byte> block, in SdfMeshShadowCascades cascades) {
        var covered = cascades.Holds(index: SdfMeshShadowCascades.CoverEntry);

        WriteCamera(block: block, offset: MeshShadowCoverCameraOffset, camera: (covered ? cascades[SdfMeshShadowCascades.CoverEntry] : default));
        WriteUInt32(block: block, offset: MeshShadowCoverTexelsOffset, value: (covered ? ((uint)cascades.CoverTexels) : 0u));
        WriteUInt32(block: block, offset: MeshShadowCountOffset, value: ((uint)cascades.Count));
        WriteSingle(block: block, offset: MeshShadowParametersOffset, value: SdfMeshShadowCascades.ConstantBias);
        WriteSingle(block: block, offset: (MeshShadowParametersOffset + sizeof(float)), value: SdfMeshShadowCascades.NormalOffsetTexels);
        WriteSingle(block: block, offset: (MeshShadowParametersOffset + (2 * sizeof(float))), value: 0f);
        WriteSingle(block: block, offset: (MeshShadowParametersOffset + (3 * sizeof(float))), value: 0f);
        for (var index = 0; (index < SdfMeshShadowCascades.LightEntries); index++) {
            var rendered = cascades.Holds(index: index);
            var entry = (rendered ? cascades.Entry(index: index) : default);

            WriteSingle(block: block, offset: (MeshShadowSlopesOffset + (index * sizeof(float))), value: entry.Slope);
            WriteUInt32(block: block, offset: (MeshShadowRolesOffset + (index * sizeof(uint))), value: (rendered ? ((uint)entry.Role) : uint.MaxValue));
            WriteUInt32(block: block, offset: (MeshShadowTexelsOffset + (index * sizeof(uint))), value: (rendered ? ((uint)cascades.TexelsOf(index: index)) : 0u));
        }

        for (var index = 0; (index < SdfMeshShadowCascades.LightEntries); index++) {
            WriteCamera(block: block, offset: (MeshShadowCascadesOffset + ((index * SdfWorldPackage.MeshShadowCascadeRows) * 16)), camera: cascades[index]);
        }
    }
    // One cascade camera's rows (SdfWorldPackage.MeshShadowCascades): position and half height, right and aspect, up and
    // near distance, forward and far distance.
    private static void WriteCamera(Span<byte> block, int offset, in SdfMeshShadowCamera camera) {
        WriteRow(block: block, offset: offset, value: camera.Position, w: camera.HalfHeight);
        WriteRow(block: block, offset: (offset + 16), value: camera.Right, w: 1f);
        WriteRow(block: block, offset: (offset + 32), value: camera.Up, w: camera.Near);
        WriteRow(block: block, offset: (offset + 48), value: camera.Forward, w: camera.Far);
    }
    /// <summary>Writes one cascade's orthographic light camera as the view a shadow cascade's raster pass draws from: the
    /// view rows the shadow pipeline's vertex stage projects with (<c>sdf-mesh-shadow.vert.hlsl</c>), the cascade's depth
    /// interval as the near and far distances, the cascade's extent, and no jitter. A cascade thins nothing: shadows
    /// read the world whole, which a view's thinning (<see cref="SdfMeshThin"/>) leaves standing.</summary>
    /// <param name="block">The pass block <see cref="Write"/> filled.</param>
    /// <param name="camera">The cascade's light camera.</param>
    /// <param name="texels">The texels along each side of the cascade's depth.</param>
    /// <param name="aspect">The camera's plane's width over its height: one for a whole cascade, the rectangle's for one
    /// rectangle of a cascade drawn through a viewport of its own.</param>
    public static void WriteShadowCamera(Span<byte> block, in SdfMeshShadowCamera camera, int texels, float aspect = 1f) {
        WriteVector3(block: block, offset: ViewPosition, value: camera.Position);
        WriteVector4(block: block, offset: ThinViewer, value: Vector4.Zero);
        WriteVector3(block: block, offset: ViewRight, value: camera.Right);
        WriteVector3(block: block, offset: ViewUp, value: camera.Up);
        WriteVector3(block: block, offset: ViewForward, value: camera.Forward);
        WriteSingle(block: block, offset: TanHalfFieldOfView, value: camera.HalfHeight);
        WriteSingle(block: block, offset: AspectRatio, value: aspect);
        WriteSingle(block: block, offset: FrustumOffset, value: 0f);
        WriteSingle(block: block, offset: (FrustumOffset + sizeof(float)), value: 0f);
        WriteSingle(block: block, offset: NearDistance, value: camera.Near);
        WriteSingle(block: block, offset: FarDistance, value: camera.Far);
        WriteUInt32(block: block, offset: ImageExtent, value: ((uint)texels));
        WriteUInt32(block: block, offset: (ImageExtent + sizeof(uint)), value: ((uint)texels));
        WriteTemporal(block: block, jitter: Vector2.Zero, historyFrames: 0, temporal: false);
    }
    /// <summary>Writes the irradiance volume the views pass reads (<see cref="SdfMeshIrradiance"/>): each level's window
    /// and spacing along each axis. A level not published writes zero spacing and views then light as without that
    /// level; a surface no published level answers reads the light the view's camera sample measured.</summary>
    /// <param name="block">The pass block <see cref="Write"/> filled.</param>
    /// <param name="volume">The volume's parameters.</param>
    public static void WriteMeshIrradiance(Span<byte> block, in SdfMeshIrradianceParameters volume) {
        var levels = Offset(member: SdfWorldPackage.MeshIrradianceLevels);
        var spacings = Offset(member: SdfWorldPackage.MeshIrradianceSpacings);

        for (var level = 0; (level < SdfMeshIrradianceProbe.Levels); level++) {
            // A level not published keeps its probe counts, which place every coarser level's slots, and reads as absent
            // by its zero spacing.
            var window = (volume.Enabled ? volume.Window(level: level) : default);
            var present = window.Present;
            var dims = ((uint)window.Dims.X) | (((uint)window.Dims.Y) << 10) | (((uint)window.Dims.Z) << 20);
            var row = (levels + (level * 16));

            // The finest level's fourth lane carries the volume's floor (SdfMeshIrradianceParameters.Floor, sdfMeshIrradianceFloor),
            // at most 2^20 and exact in a float, whether or not the level is published.
            WriteRow(block: block, offset: (spacings + (level * 16)), value: (present ? window.Spacing : Vector3.Zero), w: ((level == 0) ? volume.Floor : 0f));
            WriteUInt32(block: block, offset: row, value: unchecked((uint)window.Low.X));
            WriteUInt32(block: block, offset: (row + sizeof(uint)), value: unchecked((uint)window.Low.Y));
            WriteUInt32(block: block, offset: (row + (2 * sizeof(uint))), value: unchecked((uint)window.Low.Z));
            WriteUInt32(block: block, offset: (row + (3 * sizeof(uint))), value: dims);
        }
        var serials = Offset(member: SdfWorldPackage.MeshIrradianceGeometry);

        WriteUInt32(block: block, offset: serials, value: volume.Geometry);
        WriteUInt32(block: block, offset: (serials + sizeof(uint)), value: volume.Windows);
    }

    private static void WriteRow(Span<byte> block, int offset, Vector3 value, float w) {
        WriteVector3(block: block, offset: offset, value: value);
        WriteSingle(block: block, offset: (offset + (3 * sizeof(float))), value: w);
    }
}
