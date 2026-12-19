using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>Which compiler this is (spec/plan.md §1, compiler_id).</summary>
public static class CompilerIdentity {
    static readonly Lazy<Digest> own = new(() => Of(AppContext.BaseDirectory, typeof(CompilerIdentity).Assembly.GetName().Name!));

    /// <summary>The running compiler's.</summary>
    public static Digest Own => own.Value;

    /// <summary>
    /// The identity of the compiler in <paramref name="directory"/>: <paramref name="program"/> and every library of Puck's it reaches,
    /// each as its name and bytes, in name order.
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
            libraries.Add(name, image);
            using var pe = new PEReader(new MemoryStream(image, writable: false));
            var metadata = pe.GetMetadataReader();
            foreach (var r in metadata.AssemblyReferences) {
                if (metadata.GetString(metadata.GetAssemblyReference(r).Name) is var reference && reference.StartsWith("Puck.", StringComparison.Ordinal)) {
                    next.Push(reference);
                }
            }
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (name, image) in libraries) {
            hash.AppendData(Encoding.ASCII.GetBytes(name + "\n"));
            hash.AppendData(image);
        }
        return new Digest(hash.GetHashAndReset());
    }
}
