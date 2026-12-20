using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>Computes the compiler identity digest (<c>spec/plan.md §1</c>, <c>compiler_id</c>).</summary>
public static class CompilerIdentity {
    /// <summary>Module version IDs of the loaded compiler assemblies (files on disk may already belong to a newer build).</summary>
    static readonly Lazy<SortedDictionary<string, Guid>> loaded = new(() => {
        var all = new SortedDictionary<string, Guid>(StringComparer.Ordinal);
        void Load(Assembly a) {
            if (!all.TryAdd(a.GetName().Name!, a.ManifestModule.ModuleVersionId)) return;
            foreach (var r in a.GetReferencedAssemblies().Where(r => r.Name!.StartsWith("Puck.", StringComparison.Ordinal))) Load(Assembly.Load(r));
        }
        Load(typeof(CompilerIdentity).Assembly);
        return all;
    });

    static readonly Lazy<Digest> running = new(() => {
        var all = new ByteWriter().Str(RuntimeInformation.FrameworkDescription);
        foreach (var (name, id) in loaded.Value) all.Str(name).Bytes(id.ToByteArray());
        return Digest.Of(all.ToArray());
    });

    static readonly Lazy<Digest> own = new(() => {
        try {
            return Of(AppContext.BaseDirectory, typeof(CompilerIdentity).Assembly.GetName().Name!, loaded.Value) ?? Running;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException) {
            return Running;  // Assemblies on disk are being replaced concurrently.
        }
    });

    /// <summary>Gets a digest of the running compiler assemblies and runtime version; may differ across builds of the same source.</summary>
    public static Digest Running => running.Value;

    /// <summary>Gets the deterministic compiler digest, or <see cref="Running"/> if on-disk assemblies no longer match loaded MVids.</summary>
    public static Digest Own => own.Value;

    /// <summary>Computes the identity digest of <paramref name="program"/> and its Puck dependencies in <paramref name="directory"/>, returning null on MVid mismatch.</summary>
    /// <remarks>Non-semantic bytes (see <see cref="Code"/>) are zeroed so comments and timestamps do not invalidate cached products.</remarks>
    static Digest? Of(string directory, string program, SortedDictionary<string, Guid> ids) {
        var libraries = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var next = new Stack<string>([program]);
        while (next.TryPop(out var name)) {
            if (libraries.ContainsKey(name)) {
                continue;
            }
            var path = Path.Combine(directory, name + ".dll");
            if (!File.Exists(path)) {
                throw new FileNotFoundException($"Compiler library '{name}.dll' is missing from '{directory}', so compiler identity cannot be computed; reinstall puckc.", path);
            }
            var image = File.ReadAllBytes(path);
            using var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(image));
            var metadata = pe.GetMetadataReader();
            if (!ids.TryGetValue(name, out var id) || id != metadata.GetGuid(metadata.GetModuleDefinition().Mvid)) {
                return null;
            }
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

    /// <summary>Returns a copy of <paramref name="image"/> with non-semantic metadata zeroed (COFF timestamp, debug directory, and MVid).</summary>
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
        // ECMA-335 II.24.2.5: GUID heap indices are 1-based and entries are 16 bytes.
        var id = metadata.GetModuleDefinition().Mvid;
        code.AsSpan(headers.MetadataStartOffset + metadata.GetHeapMetadataOffset(HeapIndex.Guid) + (16 * (MetadataTokens.GetHeapOffset(id) - 1)), 16).Clear();
        return code;
    }
}
