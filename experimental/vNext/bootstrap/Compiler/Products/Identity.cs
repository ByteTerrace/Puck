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
            return Of(AppContext.BaseDirectory) ?? Running;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException) {
            return Running;  // A concurrent build may have replaced a file.
        }
    });

    /// <summary>Gets a digest of the running compiler assemblies and runtime version; may differ across builds of the same source.</summary>
    public static Digest Running => running.Value;

    /// <summary>Gets the normalized compiler digest, falling back to <see cref="Running"/> on assembly mismatch, read failure or invalid image.</summary>
    public static Digest Own => own.Value;

    /// <summary>Computes the identity digest of the running program and its Puck dependencies in <paramref name="directory"/>, or null as <see cref="Images"/>.</summary>
    /// <remarks>Hashes libraries by name in ordinal order after clearing build-specific bytes (see <see cref="Code"/>).</remarks>
    static Digest? Of(string directory) {
        if (Images(directory) is not { } images) return null;
        var w = new ByteWriter().U32(images.Count);
        foreach (var (name, image) in images) {
            using var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(image));
            var code = Code(image, pe, pe.GetMetadataReader());
            w.Str(name).U64((ulong)code.Length).Bytes(code);
        }
        return Hash.Tagged("puck.compiler.v1", w.ToArray());
    }

    /// <summary>Reads the running program and its Puck dependencies from <paramref name="directory"/>, by name in ordinal order. Null if a build has replaced one since it was loaded.</summary>
    internal static SortedDictionary<string, byte[]>? Images(string directory) {
        var (program, ids) = (typeof(CompilerIdentity).Assembly.GetName().Name!, loaded.Value);
        var libraries = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var next = new Stack<string>([program]);
        while (next.TryPop(out var name)) {
            if (libraries.ContainsKey(name)) {
                continue;
            }
            var path = Path.Combine(directory, name + ".dll");
            if (!File.Exists(path)) {
                throw new FileNotFoundException($"Compiler library `{name}.dll` was not found in `{directory}` while computing compiler identity.", path);
            }
            var image = File.ReadAllBytes(path);
            using var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(image));
            var metadata = pe.GetMetadataReader();
            if (!ids.TryGetValue(name, out var id) || id != metadata.GetGuid(metadata.GetModuleDefinition().Mvid)) {
                return null;
            }
            libraries.Add(name, image);
            foreach (var r in metadata.AssemblyReferences) {
                if (metadata.GetString(metadata.GetAssemblyReference(r).Name) is var reference && reference.StartsWith("Puck.", StringComparison.Ordinal)) {
                    next.Push(reference);
                }
            }
        }
        return libraries;
    }

    /// <summary>Copies the image and clears debug entries and their data, the COFF timestamp and the MVID. All can reflect PDB changes from comments alone.</summary>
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
