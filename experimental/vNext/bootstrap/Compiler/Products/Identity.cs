using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>Which compiler this is (spec/plan.md §1, compiler_id).</summary>
public static class CompilerIdentity {
    static readonly Lazy<Digest> own = new(() => Of(AppContext.BaseDirectory, typeof(CompilerIdentity).Assembly.GetName().Name!));

    static readonly Lazy<Digest> files = new(() => {
        var all = new ByteWriter();
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "*.dll").Order(StringComparer.Ordinal)) all.D(Digest.Of(File.ReadAllBytes(file)));
        return Digest.Of(all.ToArray());
    });

    /// <summary>The hash of all its files as they lie here. It is found in a tenth of the time, and may be another where the compiler is the same.</summary>
    public static Digest Files => files.Value;

    /// <summary>The running compiler's.</summary>
    public static Digest Own => own.Value;

    /// <summary>
    /// The identity of the compiler in <paramref name="directory"/>: <paramref name="program"/> and every library of Puck's it reaches,
    /// each as its name and code, in name order. An identity that moved too often would cost a build; one that failed to move would let a
    /// machine take another compiler's products for this one's. So a library's code is every byte of it but those <see cref="Code"/> names.
    /// </summary>
    public static Digest Of(string directory, string program) {
        var libraries = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var next = new Stack<string>([program]);
        while (next.TryPop(out var name)) {
            if (libraries.ContainsKey(name)) {
                continue;
            }
            var path = Path.Combine(directory, name + ".dll");
            if (!File.Exists(path)) {
                throw new FileNotFoundException($"the compiler's library {name}.dll is not in {directory}, so it cannot say which compiler it is; install puckc again, whole", path);
            }
            var image = File.ReadAllBytes(path);
            using var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(image));
            var metadata = pe.GetMetadataReader();
            libraries.Add(name, Code(image, pe, metadata));
            foreach (var r in metadata.AssemblyReferences) {
                if (metadata.GetString(metadata.GetAssemblyReference(r).Name) is var reference && reference.StartsWith("Puck.", StringComparison.Ordinal)) {
                    next.Push(reference);
                }
            }
        }
        var w = new ByteWriter().U32(libraries.Count);
        foreach (var (name, code) in libraries) {
            w.Str(name).U64((ulong)code.Length).Bytes(code);
        }
        return Hash.Tagged("puck.compiler.v1", w.ToArray());
    }

    /// <summary>
    /// The library with zeros where its bytes say how it was built and not what it does: the debug directory and what it points at, which
    /// hold the PDB's id and checksum (and so every comment, line ending and reference assembly the PDB records), and the two hashes of
    /// the whole file that therefore follow the PDB, the header's time stamp and the module id.
    /// </summary>
    static byte[] Code(byte[] image, PEReader pe, MetadataReader metadata) {
        var code = (byte[])image.Clone();
        var headers = pe.PEHeaders;
        code.AsSpan(headers.CoffHeaderStartOffset + 4, 4).Clear();  // IMAGE_FILE_HEADER.TimeDateStamp
        foreach (var entry in pe.ReadDebugDirectory()) {
            code.AsSpan(entry.DataPointer, entry.DataSize).Clear();
        }
        if (headers.TryGetDirectoryOffset(headers.PEHeader!.DebugTableDirectory, out var directory)) {
            code.AsSpan(directory, headers.PEHeader.DebugTableDirectory.Size).Clear();
        }
        // ECMA-335 II.24.2.5: the guid heap's entries are 16 bytes, counted from 1.
        var id = metadata.GetModuleDefinition().Mvid;
        code.AsSpan(headers.MetadataStartOffset + metadata.GetHeapMetadataOffset(HeapIndex.Guid) + (16 * (MetadataTokens.GetHeapOffset(id) - 1)), 16).Clear();
        return code;
    }
}
