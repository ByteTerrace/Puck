using System.Numerics;

namespace Puck.Maths;

public sealed partial class CompiledCurvatureSpline {
    // The final digit is the layout's version: raise it whenever the layout below changes.
    private const string Magic = "PUCKCUR2";
    // The fixed raws one segment stores ahead of its arc table: 27 coefficients, its length and station, and its two
    // handle lengths, plus the table's count.
    private const int SegmentHeaderBytes = ((31 * sizeof(long)) + sizeof(int));

    /// <summary>Writes the exact compiled coefficients and arc tables after this codec's magic.</summary>
    /// <param name="writer">The destination; it remains open.</param>
    public void Write(BinaryWriter writer) {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Write(value: Magic);
        writer.Write(value: ((byte)(Closed ? 1 : 0)));
        writer.Write(value: TotalLengthRaw);
        writer.Write(value: m_segments.Length);
        foreach (var segment in m_segments) {
            foreach (var raw in (ReadOnlySpan<long>)[
                segment.D0X, segment.D0Y, segment.D0Z, segment.D1X, segment.D1Y, segment.D1Z, segment.D2X, segment.D2Y, segment.D2Z,
                segment.E0X, segment.E0Y, segment.E0Z, segment.E1X, segment.E1Y, segment.E1Z,
                segment.LengthRaw,
                segment.P0X, segment.P0Y, segment.P0Z, segment.P1X, segment.P1Y, segment.P1Z,
                segment.P2X, segment.P2Y, segment.P2Z, segment.P3X, segment.P3Y, segment.P3Z,
                segment.StationRaw, segment.Tangent0LengthRaw, segment.Tangent1LengthRaw,
            ]) {
                writer.Write(value: raw);
            }
            writer.Write(value: segment.ArcTable.Length);
            foreach (var station in segment.ArcTable) { writer.Write(value: station); }
        }
    }
    /// <summary>Reads one compiled spline without solving or narrowing any coefficient.</summary>
    /// <param name="reader">The source; it remains open and is positioned after the spline.</param>
    /// <returns>The exact stored spline.</returns>
    /// <exception cref="InvalidDataException">The magic, stations or arc tables are invalid.</exception>
    public static CompiledCurvatureSpline Read(BinaryReader reader) {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.ReadString() != Magic) {
            throw new InvalidDataException(message: "Foreign compiled curvature spline magic.");
        }
        var closure = reader.ReadByte();
        var length = reader.ReadInt64();
        var count = reader.ReadInt32();

        if ((closure > 1) || (length <= 0) || (count <= 0) || ((closure == 1) && (count < 3))) { throw new InvalidDataException(message: "Invalid compiled curvature spline header."); }
        if (reader.BaseStream.CanSeek && (count > ((reader.BaseStream.Length - reader.BaseStream.Position) / SegmentHeaderBytes))) { throw new InvalidDataException(message: "Truncated compiled curvature spline."); }
        var segments = new CurvatureSplineSegment[count];
        var station = 0L;

        for (var index = 0; (index < count); index++) {
            var segment = new CurvatureSplineSegment {
                D0X = reader.ReadInt64(),
                D0Y = reader.ReadInt64(),
                D0Z = reader.ReadInt64(),
                D1X = reader.ReadInt64(),
                D1Y = reader.ReadInt64(),
                D1Z = reader.ReadInt64(),
                D2X = reader.ReadInt64(),
                D2Y = reader.ReadInt64(),
                D2Z = reader.ReadInt64(),
                E0X = reader.ReadInt64(),
                E0Y = reader.ReadInt64(),
                E0Z = reader.ReadInt64(),
                E1X = reader.ReadInt64(),
                E1Y = reader.ReadInt64(),
                E1Z = reader.ReadInt64(),
                LengthRaw = reader.ReadInt64(),
                P0X = reader.ReadInt64(),
                P0Y = reader.ReadInt64(),
                P0Z = reader.ReadInt64(),
                P1X = reader.ReadInt64(),
                P1Y = reader.ReadInt64(),
                P1Z = reader.ReadInt64(),
                P2X = reader.ReadInt64(),
                P2Y = reader.ReadInt64(),
                P2Z = reader.ReadInt64(),
                P3X = reader.ReadInt64(),
                P3Y = reader.ReadInt64(),
                P3Z = reader.ReadInt64(),
                StationRaw = reader.ReadInt64(),
                Tangent0LengthRaw = reader.ReadInt64(),
                Tangent1LengthRaw = reader.ReadInt64(),
                ArcTable = ReadArcTable(reader: reader),
            };

            if ((segment.StationRaw != station) || (segment.LengthRaw <= 0) || (segment.ArcTable[^1] != segment.LengthRaw) || (segment.LengthRaw > (length - station))) { throw new InvalidDataException(message: "Invalid compiled curvature spline station."); }
            station += segment.LengthRaw;
            segments[index] = segment;
        }
        if (station != length) { throw new InvalidDataException(message: "Invalid compiled curvature spline length."); }
        return new CompiledCurvatureSpline(closed: (closure == 1), segments: segments, totalLengthRaw: length);
    }

    private static long[] ReadArcTable(BinaryReader reader) {
        var count = reader.ReadInt32();

        if ((count < 65) || (count > ((1 << 16) + 1)) || !BitOperations.IsPow2(value: (count - 1))) { throw new InvalidDataException(message: "Invalid compiled curvature spline arc table size."); }
        var table = new long[count];

        for (var index = 0; (index < count); index++) {
            table[index] = reader.ReadInt64();
            if (((index == 0) && (table[index] != 0)) || ((index > 0) && (table[index] <= table[(index - 1)]))) { throw new InvalidDataException(message: "Invalid compiled curvature spline arc table station."); }
        }
        return table;
    }
}
