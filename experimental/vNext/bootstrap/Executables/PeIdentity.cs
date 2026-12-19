using System.Buffers.Binary;
using System.Text;

namespace Puck.Executables;

/// <summary>
/// The identity of a program <see cref="PeWriter"/> wrote: read back, and replaced, as a release stamps its version
/// (spec/release.md §5). The resources are the file's last section, so nothing else moves: a stamped program is, byte for
/// byte, the one linked with that identity.
/// </summary>
public static class PeIdentity {
    // Where the headers say .rsrc is: the optional header, the section's own header, its place in the file and in memory, and its size.
    static (int Optional, int Header, int File, uint Rva, int Size)? Find(ReadOnlySpan<byte> file) {
        if (file.Length < 0x200 || file[0] != 'M' || file[1] != 'Z' || U32(file, 0x3C) != 0x40 || U32(file, 0x40) != 0x4550) {
            return null;
        }
        const int optional = 0x40 + 24;
        var sections = BinaryPrimitives.ReadUInt16LittleEndian(file[0x46..]);
        var last = optional + BinaryPrimitives.ReadUInt16LittleEndian(file[0x54..]) + 40 * (sections - 1);
        if (sections == 0 || last + 40 > file.Length || !file.Slice(last, 8).SequenceEqual(".rsrc\0\0\0"u8)) {
            return null;
        }
        var (size, rva, raw, at) = (U32(file, last + 8), U32(file, last + 12), U32(file, last + 16), U32(file, last + 20));
        return size <= raw && (ulong)at + raw == (ulong)file.Length && U32(file, optional + 128) == rva && U32(file, optional + 132) == size ? (optional, last, (int)at, rva, (int)size) : null;
    }

    static uint U32(ReadOnlySpan<byte> file, int at) => BinaryPrimitives.ReadUInt32LittleEndian(file[at..]);

    /// <summary>What a program says it is, or null: no program of ours, or one linked without an identity.</summary>
    public static ProgramIdentity? Read(ReadOnlySpan<byte> file) => Find(file) is { } s ? PeResources.Read(file.Slice(s.File, s.Size), s.Rva) : null;

    /// <summary>The same program under another identity; the file must be one <see cref="Read"/> gives an identity for.</summary>
    public static byte[] Stamp(byte[] file, ProgramIdentity identity) {
        var s = Read(file) is null ? throw new ArgumentException("the program has no identity to replace") : Find(file)!.Value;
        PeResources.Check(identity);
        var bytes = PeResources.Write(identity, s.Rva);
        static uint Up(int size, uint to) => ((uint)size + to - 1) / to * to;
        var raw = Up(bytes.Length, PeWriter.FileAlignment);
        var made = new byte[s.File + (int)raw];
        file.AsSpan(0, s.File).CopyTo(made);
        bytes.CopyTo(made, s.File);
        void Put(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(made.AsSpan(at), value);
        Put(s.Optional + 8, U32(file, s.Optional + 8) - U32(file, s.Header + 16) + raw);          // SizeOfInitializedData
        Put(s.Optional + 56, s.Rva + Up(bytes.Length, PeWriter.SectionAlignment));                  // SizeOfImage
        Put(s.Optional + 132, (uint)bytes.Length);                                                   // the resource directory's size
        Put(s.Header + 8, (uint)bytes.Length);                                                       // VirtualSize
        Put(s.Header + 16, raw);                                                                     // SizeOfRawData
        return made;
    }
}
