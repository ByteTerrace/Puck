using System.Buffers.Binary;

namespace Puck.Executables;

/// <summary>
/// Inspects and strips the Authenticode certificate table (data directory 4) and header checksum of a PE file written by <see cref="PeWriter"/>.
/// </summary>
public static class PeSignature {
    const int Optional = 0x40 + 24, CheckSum = Optional + 64, Entry = Optional + 112 + 8 * 4;

    static uint U32(ReadOnlySpan<byte> file, int at) => BinaryPrimitives.ReadUInt32LittleEndian(file[at..]);

    /// <summary>Returns whether the PE header references a non-empty certificate table.</summary>
    public static bool Has(ReadOnlySpan<byte> file) => file.Length >= PeWriter.FileAlignment && U32(file, 0x3C) == 0x40 && (U32(file, Entry) | U32(file, Entry + 4)) != 0;

    /// <summary>
    /// Removes the trailing Authenticode certificate table and zeroes its directory entry and header checksum.
    /// </summary>
    /// <remarks>Returns an unsigned copy unchanged, or <see langword="null"/> if the certificate table is malformed or not at EOF.</remarks>
    public static byte[]? Remove(ReadOnlySpan<byte> file) {
        if (!Has(file)) {
            return file.ToArray();
        }
        var (at, size) = (U32(file, Entry), U32(file, Entry + 4));
        if (at < PeWriter.FileAlignment || at % 8 != 0 || size == 0 || (ulong)at + size != (ulong)file.Length) {
            return null;
        }
        // Validate each 8-byte-aligned WIN_CERTIFICATE record (revision 2.0, PKCS#7 signed data = 0x0002_0200).
        for (var p = (ulong)at; p < (ulong)file.Length;) {
            if (p + 8 > (ulong)file.Length) {
                return null;
            }
            var length = U32(file, (int)p);
            if (length <= 8 || p + length > (ulong)file.Length || U32(file, (int)p + 4) != 0x0002_0200) {
                return null;
            }
            p += (length + 7ul) / 8 * 8;
        }
        var body = file[..(int)at].ToArray();
        body.AsSpan(CheckSum, 4).Clear();
        body.AsSpan(Entry, 8).Clear();
        return body;
    }
}
