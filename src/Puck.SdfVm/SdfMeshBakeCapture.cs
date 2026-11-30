using System.Buffers.Binary;
using System.Text;

namespace Puck.SdfVm;

/// <summary>
/// One mesh bake batch's gradient dispatch, captured from a running World so the gradient kernel can be run again on the
/// same inputs with any SPIR-V and its every sample compared against the CPU (<c>puck shaders replay-bake</c>): the pass
/// block, every buffer the gradient kernel reads (the program's words, the dynamic transforms, the sampled table, the
/// point table and the instance masks the mask kernel wrote), the samples the device wrote, and the CPU's answer to each
/// lattice that asks for gradients (<see cref="SdfMeshCpuField.Answer"/>) with which of its gradients are exact.
/// <para>The file is the magic <c>PUCKBKC1</c>, then named sections: each a UTF-8 name prefixed by its byte length (one
/// byte), then its byte length (a little-endian 64-bit integer), then its bytes. Readers ignore sections they do not
/// know.</para>
/// </summary>
public sealed class SdfMeshBakeCapture {
    /// <summary>The section holding the pass block's bytes.</summary>
    public const string PassBlock = "pass-block";
    /// <summary>The section holding the program's words as the World set bound them.</summary>
    public const string ProgramWords = "program-words";
    /// <summary>The section holding the dynamic transforms as the World set bound them.</summary>
    public const string DynamicTransforms = "dynamic-transforms";
    /// <summary>The section holding the batch's sampled table: its directory, then each snapshot's values.</summary>
    public const string SampledValues = "sampled-values";
    /// <summary>The section holding the batch's point table, 16 bytes a row.</summary>
    public const string Points = "points";
    /// <summary>The section holding the instance masks the mask kernel wrote.</summary>
    public const string InstanceMasks = "instance-masks";
    /// <summary>The section holding the samples the device wrote, every lattice's output in dispatch order.</summary>
    public const string DeviceSamples = "device-samples";
    /// <summary>The section holding the CPU's samples in the same layout, zero for a lattice the CPU does not answer.</summary>
    public const string OracleSamples = "oracle-samples";
    /// <summary>The section holding one byte a sample of the batch, the lattices' samples back to back in dispatch order:
    /// one where the CPU's gradient took the four taps (<see cref="SdfMeshCpuField"/>), zero where it is the exact walk's
    /// or the CPU did not answer the sample's lattice.</summary>
    public const string OracleTaps = "oracle-taps";
    /// <summary>The section holding each lattice's description, five little-endian 32-bit integers a lattice: its output's
    /// byte offset, its samples, its output mode (3 for a points lattice with gradients), whether the oracle answered it
    /// (one or zero), and its selector.</summary>
    public const string Lattices = "lattices";
    /// <summary>The section holding the gradient dispatch's group count along x, a little-endian 32-bit integer.</summary>
    public const string Groups = "groups";
    /// <summary>The section holding a UTF-8 note on where the capture came from: the World's document, the device and
    /// whether the glyph atlas the kernel samples was the filler.</summary>
    public const string Note = "note";

    private static readonly byte[] Magic = "PUCKBKC1"u8.ToArray();
    private readonly Dictionary<string, byte[]> m_sections = new(comparer: StringComparer.Ordinal);

    /// <summary>Gets the sections by name.</summary>
    public IReadOnlyDictionary<string, byte[]> Sections => m_sections;

    /// <summary>Returns a section's bytes.</summary>
    /// <param name="name">The section's name.</param>
    /// <returns>The bytes.</returns>
    /// <exception cref="InvalidDataException">The capture holds no section of that name.</exception>
    public byte[] this[string name] => (m_sections.TryGetValue(key: name, value: out var bytes) ? bytes : throw new InvalidDataException(message: $"The bake capture holds no '{name}' section."));

    /// <summary>Sets a section's bytes, replacing any of the same name.</summary>
    /// <param name="name">The section's name, at most 255 UTF-8 bytes.</param>
    /// <param name="bytes">The bytes, which the capture keeps.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or longer than 255 UTF-8 bytes.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="bytes"/> is <see langword="null"/>.</exception>
    public void Set(string name, byte[] bytes) {
        ArgumentNullException.ThrowIfNull(argument: bytes);
        if (string.IsNullOrEmpty(value: name) || (Encoding.UTF8.GetByteCount(s: name) > byte.MaxValue)) { throw new ArgumentException(message: "A section name is 1 to 255 UTF-8 bytes.", paramName: nameof(name)); }
        m_sections[name] = bytes;
    }

    /// <summary>Writes the capture to a file, replacing it.</summary>
    /// <param name="path">The file's path.</param>
    public void Write(string path) {
        using var stream = File.Create(path: path);
        Span<byte> length = stackalloc byte[sizeof(long)];

        stream.Write(buffer: Magic);
        foreach (var (name, bytes) in m_sections) {
            var encoded = Encoding.UTF8.GetBytes(s: name);

            stream.WriteByte(value: (byte)encoded.Length);
            stream.Write(buffer: encoded);
            BinaryPrimitives.WriteInt64LittleEndian(destination: length, value: bytes.LongLength);
            stream.Write(buffer: length);
            stream.Write(buffer: bytes);
        }
    }

    /// <summary>Reads a capture from a file.</summary>
    /// <param name="path">The file's path.</param>
    /// <returns>The capture.</returns>
    /// <exception cref="InvalidDataException">The file is not a bake capture, or a section is cut short.</exception>
    public static SdfMeshBakeCapture Read(string path) {
        var bytes = File.ReadAllBytes(path: path);
        var capture = new SdfMeshBakeCapture();

        if ((bytes.Length < Magic.Length) || !bytes.AsSpan(start: 0, length: Magic.Length).SequenceEqual(other: Magic)) { throw new InvalidDataException(message: $"'{path}' is not a bake capture."); }

        var at = Magic.Length;

        while (at < bytes.Length) {
            var nameLength = bytes[at++];

            if ((at + nameLength + sizeof(long)) > bytes.Length) { throw new InvalidDataException(message: $"'{path}' is cut short in a section's header."); }

            var name = Encoding.UTF8.GetString(bytes: bytes, index: at, count: nameLength);

            at += nameLength;

            var length = BinaryPrimitives.ReadInt64LittleEndian(source: bytes.AsSpan(start: at, length: sizeof(long)));

            at += sizeof(long);
            if ((length < 0) || (length > (bytes.Length - at))) { throw new InvalidDataException(message: $"'{path}' is cut short in section '{name}'."); }
            capture.m_sections[name] = bytes.AsSpan(start: at, length: (int)length).ToArray();
            at += (int)length;
        }
        return capture;
    }
}
