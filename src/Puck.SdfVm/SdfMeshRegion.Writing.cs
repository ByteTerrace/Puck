namespace Puck.SdfVm;

public static partial class SdfMeshRegion {
    // The full layout and landing slices share this writer. A slice may begin or end inside any
    // record. Only the two split records need clipping, and unrelated vertices need no encoding.
    internal static void WriteMeshSlice(in SdfMesh.Held held, SdfMeshRegionMesh placement, int first, Span<uint> destination) {
        var mesh = held.Mesh;
        const int RelativeGlass = (1 << (31 - SdfKernelInterfaces.MeshLevelShift)) - 1;
        var last = mesh.Levels.Count + (mesh.Clusters is { } partition ? partition.Count * partition.Levels : 0);
        if (last >= RelativeGlass) {
            throw new ArgumentException("The mesh's levels and clusters exceed the indirect draw identity.", nameof(held));
        }

        var window = new MeshWindow(first, destination);
        var positions = held.Positions.Span;
        var normals = held.Normals.Span;
        var grid = mesh.VertexGrid;
        var vertexWord = placement.VertexWord + SdfMeshVertexGrid.HeaderWords;
        Span<uint> scratch = stackalloc uint[SdfMeshVertexGrid.HeaderWords];
        if (window.Overlaps(placement.VertexWord, scratch.Length)) {
            grid.WriteHeader(scratch);
            window.Write(placement.VertexWord, scratch);
        }
        var (begin, end) = window.Records(vertexWord, SdfMeshRecord.VertexWords, positions.Length);
        for (var vertex = begin; vertex < end; vertex++) {
            var normal = normals.IsEmpty ? 0u : SdfMeshVertexGrid.NormalCode(normals[vertex]);
            var word = vertexWord + vertex * SdfMeshRecord.VertexWords;
            var offset = word - first;
            if (offset >= 0 && offset <= destination.Length - SdfMeshRecord.VertexWords) {
                grid.WriteVertex(positions[vertex], normal, destination.Slice(offset, SdfMeshRecord.VertexWords));
            } else {
                grid.WriteVertex(positions[vertex], normal, scratch);
                window.Write(word, scratch[..SdfMeshRecord.VertexWords]);
            }
        }

        var materialWord = placement.MaterialWord;
        var indexWord = placement.IndexWord;
        for (var level = 0; level <= mesh.Levels.Count; level++) {
            var materials = held.LevelMaterials(level).Span;
            var indices = held.LevelIndices(level).Span;
            window.Write(materialWord, materials);
            window.Write(indexWord, indices);
            materialWord += materials.Length;
            indexWord += indices.Length;
        }

        // The level table and cluster table both index the concatenation of all levels.
        var firstTriangle = 0;
        Span<int> levelFirst = stackalloc int[SdfMeshClusters.MostLevels];
        for (var level = 0; level <= mesh.Levels.Count; level++) {
            var triangles = level == 0 ? mesh.TriangleCount : mesh.Levels[level - 1].TriangleCount;
            if (level < levelFirst.Length) { levelFirst[level] = firstTriangle; }
            scratch[0] = (uint)firstTriangle;
            scratch[1] = (uint)(3 * triangles);
            scratch[2] = BitConverter.SingleToUInt32Bits(level == 0 ? 0f : mesh.Levels[level - 1].Error);
            window.Write(indexWord, scratch[..3]);
            indexWord += 3;
            firstTriangle += triangles;
        }
        if (mesh.Clusters is { } clusters) {
            if (window.Overlaps(indexWord, clusters.TableWords)) {
                Span<uint> table = stackalloc uint[clusters.TableWords];
                clusters.Write(levelFirst, table);
                window.Write(indexWord, table);
            }
        } else {
            window.Write(indexWord, [0u, 0u]);
        }
        if (mesh.VertexMembers.IsEmpty) { return; }

        var members = mesh.Members.Span;
        var memberWord = placement.SkinWord + 1;
        scratch[0] = (uint)members.Length;
        window.Write(placement.SkinWord, scratch[..1]);
        (begin, end) = window.Records(memberWord, SdfMeshRecord.MemberWords, members.Length);
        for (var member = begin; member < end; member++) {
            var (offset, position, orientation) = members[member];
            scratch[0] = unchecked((uint)offset);
            scratch[1] = BitConverter.SingleToUInt32Bits(position.X);
            scratch[2] = BitConverter.SingleToUInt32Bits(position.Y);
            scratch[3] = BitConverter.SingleToUInt32Bits(position.Z);
            scratch[4] = BitConverter.SingleToUInt32Bits(orientation.X);
            scratch[5] = BitConverter.SingleToUInt32Bits(orientation.Y);
            scratch[6] = BitConverter.SingleToUInt32Bits(orientation.Z);
            scratch[7] = BitConverter.SingleToUInt32Bits(orientation.W);
            window.Write(memberWord + member * SdfMeshRecord.MemberWords, scratch[..SdfMeshRecord.MemberWords]);
        }
        var vertexMembers = mesh.VertexMembers.Span;
        var skinWord = memberWord + members.Length * SdfMeshRecord.MemberWords;
        (begin, end) = window.Records(skinWord, SdfMeshRecord.SkinVertexWords, vertexMembers.Length);
        for (var vertex = begin; vertex < end; vertex++) {
            var influence = mesh.Influences.IsEmpty ? SdfMeshInfluence.Rigid : mesh.Influences.Span[vertex];
            scratch[0] = vertexMembers[vertex];
            scratch[1] = influence.Blend;
            scratch[2] = influence.GradientXY;
            scratch[3] = influence.GradientZ;
            window.Write(skinWord + vertex * SdfMeshRecord.SkinVertexWords, scratch[..SdfMeshRecord.SkinVertexWords]);
        }
    }

    private readonly ref struct MeshWindow(int first, Span<uint> destination) {
        private readonly Span<uint> m_destination = destination;
        public bool Overlaps(int word, int length) => word < first + m_destination.Length && word + length > first;

        public (int Begin, int End) Records(int word, int stride, int count) {
            var start = Math.Max(first - word, 0);
            var words = Math.Max(first + m_destination.Length - word, 0);
            return (start / stride, Math.Min(count, (int)(((long)words + stride - 1) / stride)));
        }

        public void Write(int word, scoped ReadOnlySpan<uint> source) {
            if (!Overlaps(word, source.Length)) { return; }
            var offset = Math.Max(word - first, 0);
            var skip = Math.Max(first - word, 0);
            source.Slice(skip, Math.Min(source.Length - skip, m_destination.Length - offset)).CopyTo(m_destination[offset..]);
        }
    }
}
