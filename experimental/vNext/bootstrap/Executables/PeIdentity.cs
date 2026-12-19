using System.Buffers.Binary;
using System.Text;

namespace Puck.Executables;

/// <summary>
/// The identity of a program <see cref="PeWriter"/> wrote: read back, and replaced, as a release stamps its version
/// (spec/release.md §5). A stamp takes the file back to its sections and gives them to the writer's own
/// <see cref="PeWriter.File"/> with the new resources last, so a stamped program is, byte for byte, the one linked with that identity,
/// and has no signature: the one it had was of other bytes.
/// </summary>
public static class PeIdentity {
    sealed record Program(PeSubsystem Subsystem, uint Entry, (uint, uint)[] Directories, List<PeWriter.Section> Sections, ProgramIdentity Identity);

    /// <summary>The program in a file, or null unless the writer makes that very file of what was read.</summary>
    static Program? Open(ReadOnlySpan<byte> given) {
        // A signed program is the one that was signed: its signature is looked past, and nothing else.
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

    /// <summary>What a program says it is, or null: no program of ours, or one linked without an identity.</summary>
    public static ProgramIdentity? Read(ReadOnlySpan<byte> file) => Open(file)?.Identity;

    /// <summary>The same program under another identity; the file must be one <see cref="Read"/> gives an identity for.</summary>
    public static byte[] Stamp(byte[] file, ProgramIdentity identity) {
        var p = Open(file) ?? throw new ArgumentException("the program has no identity to replace");
        PeResources.Check(identity);
        return PeWriter.File(p.Subsystem, p.Entry, p.Directories, [.. p.Sections.SkipLast(1), PeWriter.Resources(identity)], identity);
    }
}
