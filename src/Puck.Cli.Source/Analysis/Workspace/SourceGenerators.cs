using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using Puck.Abstractions;
using Puck.Confinement;

namespace Puck.Cli.Analysis;

/// <summary>
/// The source generators a target's projects compile with. One built by a project of the target is compiled here from the
/// state's own sources, never taken from a build output that may be missing or older, so generated code belongs to the state an
/// answer names. Assemblies under the checkout are loaded from their bytes and hold no file a build would replace.
/// </summary>
public sealed class SourceGenerators(string directory) {
    private const int KeptBuilds = 4;

    private readonly ConcurrentDictionary<(string Path, string Version), AnalyzerFileReference?> m_references = new();
    // One for each directory: two packs can each carry an assembly of one name, beside the dependencies it was built with.
    private readonly ConcurrentDictionary<string, Loader> m_shared = new(comparer: PuckPaths.Comparer);
    private readonly SemaphoreSlim m_compiling = new(initialCount: 1);

    /// <summary>The reference to an analyzer assembly, when it holds a generator for C#.</summary>
    /// <param name="path">The assembly's full path.</param>
    /// <param name="file">The assembly as the state holds it, or <see langword="null"/> for a package's or the SDK's, which
    /// never changes in place.</param>
    /// <param name="problem">Why it could not be loaded, or <see langword="null"/>.</param>
    /// <returns>The reference, or <see langword="null"/> for an assembly that generates nothing.</returns>
    public AnalyzerFileReference? Of(string path, CodeFile? file, out string? problem) {
        return Load(loader: ((file is null) ? m_shared.GetOrAdd(key: Path.GetDirectoryName(path: path)!, valueFactory: static _ => new Loader()) : new Loader()), path: path, problem: out problem, version: ((file is null) ? string.Empty : VersionOf(file: file)));
    }
    /// <summary>Whether a version of a generator was loaded already.</summary>
    public bool Holds(string version) => m_references.Keys.Any(predicate: key => (key.Version == version));
    /// <summary>What tells one build of an assembly under the checkout from the next.</summary>
    public static string VersionOf(CodeFile file) => $"{file.Digest.A:x16}{file.Digest.B:x16}";
    /// <summary>Compiles a generator from a project's sources and refers to the result.</summary>
    /// <param name="project">The project.</param>
    /// <param name="key">What identifies its sources, references and options.</param>
    /// <param name="cancellationToken">Cancels the compile.</param>
    /// <returns>The reference, or why there is none.</returns>
    public async Task<(AnalyzerFileReference? Reference, string? Problem)> CompileAsync(Project project, string key, CancellationToken cancellationToken) {
        // Every project that uses the generator asks for it at once, and one compile serves them all.
        await m_compiling.WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        try {
            return await CompileOneAsync(cancellationToken: cancellationToken, key: key, project: project).ConfigureAwait(continueOnCapturedContext: false);
        } finally {
            _ = m_compiling.Release();
        }
    }

    private async Task<(AnalyzerFileReference? Reference, string? Problem)> CompileOneAsync(Project project, string key, CancellationToken cancellationToken) {
        foreach (var ((_, version), held) in m_references) { if (version == key) { return (held, null); } }
        var folder = Path.Combine(path1: directory, path2: "generators", path3: key);
        var path = Path.Combine(path1: folder, path2: $"{project.AssemblyName}.dll");

        if (!File.Exists(path: path)) {
            if (await project.GetCompilationAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false) is not { } compilation) { return (null, "it has no compilation"); }
            using var image = new MemoryStream();
            var emitted = compilation.Emit(cancellationToken: cancellationToken, peStream: image);

            if (!emitted.Success) { return (null, emitted.Diagnostics.First(predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error)).ToString()); }
            try {
                _ = Directory.CreateDirectory(path: folder);
                AtomicFile.WriteAllBytes(bytes: image.ToArray(), path: path);
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                // A session that cannot write the checkout's store keeps its own copy.
                folder = Path.Combine(path1: Path.GetTempPath(), path2: "puck-generators", path3: key);
                path = Path.Combine(path1: folder, path2: Path.GetFileName(path: path));
                try {
                    _ = Directory.CreateDirectory(path: folder);
                    AtomicFile.WriteAllBytes(bytes: image.ToArray(), path: path);
                } catch (Exception second) when ((second is IOException or UnauthorizedAccessException)) {
                    return (null, $"its assembly cannot be written: {exception.Message}");
                }
            }
            Prune(kept: folder);
        }
        return (Load(loader: new Loader(), path: path, problem: out var problem, version: key), problem);
    }
    private static void Prune(string kept) {
        try {
            foreach (var old in new DirectoryInfo(path: Path.GetDirectoryName(path: kept)!).EnumerateDirectories().OrderByDescending(keySelector: static folder => folder.LastWriteTimeUtc).Skip(count: KeptBuilds).Where(predicate: folder => !PuckPaths.Comparer.Equals(x: folder.FullName, y: kept))) { old.Delete(recursive: true); }
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            // Another process is reading or pruning it; the next compile prunes again.
        }
    }
    private AnalyzerFileReference? Load(string path, string version, Loader loader, out string? problem) {
        string? failure = null;
        var loaded = m_references.GetOrAdd(key: (path, version), valueFactory: _ => {
            var reference = new AnalyzerFileReference(assemblyLoader: loader, fullPath: path);

            reference.AnalyzerLoadFailed += (_, args) => {
                // An assembly with no analyzer or generator in it is a dependency of one that has them.
                if (args.ErrorCode != AnalyzerLoadFailureEventArgs.FailureErrorCode.NoAnalyzers) { failure ??= args.Message; }
            };
            loader.AddDependencyLocation(fullPath: path);
            return (reference.GetGenerators(language: LanguageNames.CSharp).IsEmpty ? null : reference);
        });

        problem = failure;
        return loaded;
    }

    // Loads each assembly once, from its bytes. What the CLI itself runs on (the compiler, the base library) comes from the
    // CLI, so a generator's types are the ones the compilation here knows.
    private sealed class Loader : AssemblyLoadContext, IAnalyzerAssemblyLoader {
        private readonly ConcurrentDictionary<string, byte> m_directories = new(comparer: PuckPaths.Comparer);
        private readonly ConcurrentDictionary<string, Lazy<Assembly>> m_loaded = new(comparer: PuckPaths.Comparer);

        public Loader() : base(isCollectible: true, name: "puck-analysis-generators") { }

        public void AddDependencyLocation(string fullPath) => _ = m_directories.TryAdd(key: Path.GetDirectoryName(path: fullPath)!, value: 0);
        public Assembly LoadFromPath(string fullPath) => m_loaded.GetOrAdd(key: fullPath, valueFactory: path => new Lazy<Assembly>(valueFactory: () => {
            using var image = new MemoryStream(buffer: File.ReadAllBytes(path: path), writable: false);

            return LoadFromStream(assembly: image);
        })).Value;

        protected override Assembly? Load(AssemblyName assemblyName) {
            try {
                return Default.LoadFromAssemblyName(assemblyName: assemblyName);
            } catch (Exception exception) when ((exception is FileNotFoundException or FileLoadException)) {
                foreach (var folder in m_directories.Keys) {
                    if ((Path.Combine(path1: folder, path2: $"{assemblyName.Name}.dll") is { } path) && File.Exists(path: path)) { return LoadFromPath(fullPath: path); }
                }
                return null;
            }
        }
    }
}
