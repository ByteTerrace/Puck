using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

public sealed partial class SdfMeshBakeCapture {
    /// <summary>Three little-endian integers recording the geometry operation (1 crossings, 2 contour),
    /// the number of active rows and the group selector. Absent for a gradient and surface dispatch.</summary>
    public const string Geometry = "geometry";

    /// <summary>Gets the kernel to replay. A gradient dispatch also needs the surface kernel.</summary>
    public SdfKernel Kernel => GeometryInfo?.Kind switch {
        SdfGeometryKind.Crossings => SdfKernel.MeshBakeCrossings,
        SdfGeometryKind.Contour => SdfKernel.MeshBakeContour,
        _ => SdfKernel.MeshBakeGradient,
    };

    /// <summary>Copies the geometry dispatch's input, device answers and pass parameters. Replay derives
    /// the CPU answers afresh from these exact inputs.</summary>
    /// <param name="packet">The packet, after readback and before disposal.</param>
    /// <param name="selector">The group that submitted the packet.</param>
    /// <param name="note">The World the packet came from.</param>
    /// <returns>A self-contained capture of the dispatch.</returns>
    public static SdfMeshBakeCapture FromGeometry(SdfGeometryPackets.Packet packet, int selector, string note) {
        ArgumentNullException.ThrowIfNull(packet);
        var file = new SdfMeshBakeCapture();
        var metadata = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(metadata, packet.Kind == SdfGeometryKind.Crossings ? 1 : 2);
        BinaryPrimitives.WriteInt32LittleEndian(metadata.AsSpan(4), packet.Rows);
        BinaryPrimitives.WriteInt32LittleEndian(metadata.AsSpan(8), selector);
        var block = new byte[SdfMeshBakeBlock.SizeBytes];
        SdfMeshBakeBlock.WriteGeometry(block, packet.Rows);
        var groups = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(groups, (uint)((packet.Rows + 63) / 64));
        // The input table is bound as float4 even when a crossing packet ends partway through a vector.
        var points = new byte[((packet.Input.Length + 3) & ~3) * sizeof(uint)];
        MemoryMarshal.AsBytes(packet.Input.Span).CopyTo(points);
        file.Set(Geometry, metadata);
        file.Set(PassBlock, block);
        file.Set(Groups, groups);
        file.Set(Points, points);
        file.Set(DeviceSamples, MemoryMarshal.AsBytes(packet.Output.Span).ToArray());
        file.Set(Note, Encoding.UTF8.GetBytes(note));
        return file;
    }

    internal (SdfGeometryKind Kind, int Rows, int Selector)? GeometryInfo {
        get {
            if (!Sections.TryGetValue(Geometry, out var metadata)) { return null; }
            if (metadata.Length != 12) { throw new InvalidDataException("Incomplete geometry capture header."); }
            var kind = BinaryPrimitives.ReadInt32LittleEndian(metadata) switch {
                1 => SdfGeometryKind.Crossings,
                2 => SdfGeometryKind.Contour,
                _ => throw new InvalidDataException("Unknown geometry capture operation."),
            };
            var rows = BinaryPrimitives.ReadInt32LittleEndian(metadata.AsSpan(4));
            var selector = BinaryPrimitives.ReadInt32LittleEndian(metadata.AsSpan(8));
            var (input, output) = SdfGeometryPackets.Width(kind);
            var limit = kind == SdfGeometryKind.Crossings ? SdfGeometryPackets.MaxRows : SdfGeometryPackets.MaxContourRows;
            if (rows < 1 || rows > limit || this[Points].Length != ((rows * input + 3) & ~3) * sizeof(uint)
                || this[DeviceSamples].Length != rows * output * sizeof(uint)
                || this[Groups].Length != 4 || BinaryPrimitives.ReadUInt32LittleEndian(this[Groups]) != (rows + 63) / 64) {
                throw new InvalidDataException("Geometry capture dimensions do not match its packet.");
            }
            Span<byte> block = stackalloc byte[SdfMeshBakeBlock.SizeBytes];
            SdfMeshBakeBlock.WriteGeometry(block, rows);
            if (!block.SequenceEqual(this[PassBlock])) { throw new InvalidDataException("Geometry pass block does not match its packet."); }
            return (kind, rows, selector);
        }
    }
}
