using System.Buffers.Binary;
using System.Text;

namespace Puck.Executables;

/// <summary>
/// Reads and replaces the <see cref="ProgramIdentity"/> resource section of an executable produced by <see cref="PeWriter"/>.
/// </summary>
/// <remarks>
/// Rebuilds the PE deterministically with the updated <c>.rsrc</c> section last and strips any existing Authenticode signature.
/// </remarks>
public static class PeIdentity {
    sealed record Program(PeSubsystem Subsystem, uint Entry, (uint, uint)[] Directories, List<PeWriter.Section> Sections, ProgramIdentity Identity);

    /// <summary>Parses a PE file, returning <see langword="null"/> unless re-encoding produces byte-identical unsigned output.</summary>
    static Program? Open(ReadOnlySpan<byte> given) {
        // Ignore any trailing Authenticode signature when verifying layout.
        var file = PeSignature.Remove(given).AsSpan();
        const int coff = 0x44, optional = coff + 20;
        if (file.Length < PeWriter.FileAlignment || U32(file, 0x3C) != 0x40) {
            return null;
        }
        var count = U16(file, coff + 2);
        var table = optional + U16(file, coff + 16);
        if (count == 0 || table < optional + 240 || table + 40 * count > file.Length) {
            return null;
        }
        var sections = new List<PeWriter.Section>();
        for (var at = table; at < table + 40 * count; at += 40) {
            var (size, place) = (U32(file, at + 8), U32(file, at + 20));
            if ((ulong)place + size > (ulong)file.Length) {
                return null;
            }
            sections.Add(new(Encoding.ASCII.GetString(file.Slice(at, 8)).TrimEnd('\0'), file.Slice((int)place, (int)size).ToArray(), U32(file, at + 36)));
        }
        if (PeResources.Read(sections[^1].Bytes, U32(file, table + 40 * (count - 1) + 12)) is not { } identity) {
            return null;
        }
        var directories = new (uint, uint)[16];
        foreach (var d in PeWriter.Directories) {
            directories[d] = (U32(file, optional + 112 + 8 * d), U32(file, optional + 116 + 8 * d));
        }
        var program = new Program((PeSubsystem)U16(file, optional + 68), U32(file, optional + 16), directories, sections, identity);
        return file.SequenceEqual(PeWriter.File(program.Subsystem, program.Entry, directories, sections, identity)) ? program : null;
    }

    static uint U32(ReadOnlySpan<byte> file, int at) => BinaryPrimitives.ReadUInt32LittleEndian(file[at..]);
    static int U16(ReadOnlySpan<byte> file, int at) => BinaryPrimitives.ReadUInt16LittleEndian(file[at..]);

    /// <summary>Returns the embedded <see cref="ProgramIdentity"/>, or <see langword="null"/> if absent or unrecognized.</summary>
    public static ProgramIdentity? Read(ReadOnlySpan<byte> file) => Open(file)?.Identity;

    /// <summary>Returns a copy of <paramref name="file"/> with its <see cref="ProgramIdentity"/> replaced and any signature removed. Requires a file that <see cref="Read"/> recognizes.</summary>
    public static byte[] Stamp(byte[] file, ProgramIdentity identity) {
        var p = Open(file) ?? throw new ArgumentException("Cannot stamp the program because its PE identity is missing or unrecognized");
        PeResources.Check(identity);
        return PeWriter.File(p.Subsystem, p.Entry, p.Directories, [.. p.Sections.SkipLast(1), PeWriter.Resources(identity)], identity);
    }
}
