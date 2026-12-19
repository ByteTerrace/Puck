using System.Buffers.Binary;

namespace Puck.Executables;

/// <summary>
/// An Authenticode signature's place in a program <see cref="PeWriter"/> wrote (spec/release.md §5): the attribute certificate
/// table after the last section, its entry (directory 4, whose address is a place in the file) and the header's CheckSum.
/// </summary>
public static class PeSignature {
    const int Optional = 0x40 + 24, CheckSum = Optional + 64, Entry = Optional + 112 + 8 * 4;

    static uint U32(ReadOnlySpan<byte> file, int at) => BinaryPrimitives.ReadUInt32LittleEndian(file[at..]);

    /// <summary>Whether the file's certificate table entry names anything.</summary>
    public static bool Has(ReadOnlySpan<byte> file) => file.Length >= PeWriter.FileAlignment && U32(file, 0x3C) == 0x40 && (U32(file, Entry) | U32(file, Entry + 4)) != 0;

    /// <summary>
    /// The program without its signature: the table cut off, its entry and the CheckSum 0, and nothing else touched. An unsigned
    /// file is given as it is; null where the table is not whole certificates at the file's very end.
    /// </summary>
    public static byte[]? Remove(ReadOnlySpan<byte> file) {
        if (!Has(file)) {
            return file.ToArray();
        }
        var (at, size) = (U32(file, Entry), U32(file, Entry + 4));
        if (at < PeWriter.FileAlignment || at % 8 != 0 || size == 0 || (ulong)at + size != (ulong)file.Length) {
            return null;
        }
        // WIN_CERTIFICATE: its length, revision 2.0, PKCS signed data, the certificate; each begins on 8 bytes.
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
