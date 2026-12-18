using System.Buffers;
using System.Collections;
using System.Text;
using Puck.Assets;

namespace Puck.World;

/// <summary>One derivation a compiled world stores the product of: a chunk code, and how to derive, load, and
/// re-check it. A derivation carries no version of its own: the compiled world's header keys the engine build, which
/// moves with any change to code a derivation can run, so a world written before the change is ignored whole.</summary>
public interface ICompiledWorldChunk {
    /// <summary>Gets the chunk's code.</summary>
    ChunkCode Code { get; }
    /// <summary>Gets the codes of the earlier chunks whose products this derivation reads; when a boot derives one of
    /// them afresh, it derives this chunk afresh too rather than keeping it.</summary>
    IReadOnlyList<ChunkCode> DependsOn { get; }

    /// <summary>Returns the current content hash of one input the derivation recorded.</summary>
    /// <param name="context">The world the input is read for; its authored definition's
    /// <see cref="WorldDefinition.DocumentDirectory"/> roots a document-relative input.</param>
    /// <param name="name">The input's name, as the derivation recorded it.</param>
    /// <returns>The input's content hash now, or <see langword="null"/> when it is absent.</returns>
    AssetContentHash? ReadInput(CompiledWorldContext context, string name);
    /// <summary>Derives the chunk's product and leaves <paramref name="context"/> as loading that product would.</summary>
    /// <param name="context">The world being compiled; earlier chunks' products are already in it.</param>
    /// <param name="product">The payload and the inputs it read, or <see langword="null"/> on refusal.</param>
    /// <param name="reason">The named refusal, or empty on success.</param>
    /// <returns><see langword="true"/> when the product derived.</returns>
    bool TryDerive(CompiledWorldContext context, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out CompiledWorldProduct? product, out string reason);
    /// <summary>Loads a stored payload into <paramref name="context"/>.</summary>
    /// <param name="context">The world being booted; earlier chunks' products are already in it.</param>
    /// <param name="payload">The stored payload.</param>
    /// <param name="reason">Why the payload cannot be loaded, or empty on success.</param>
    /// <returns><see langword="true"/> when the payload loaded; otherwise the chunk is derived instead.</returns>
    bool TryLoad(CompiledWorldContext context, ReadOnlyMemory<byte> payload, out string reason);
}
/// <summary>A derivation's product: the payload a chunk stores and the inputs the derivation read beyond the
/// definition, in ordinal order of their names.</summary>
/// <param name="Payload">The payload.</param>
/// <param name="Inputs">The inputs read.</param>
public sealed record CompiledWorldProduct(ReadOnlyMemory<byte> Payload, IReadOnlyList<ChunkInput> Inputs);
/// <summary>The world a compiled world's chunks are derived for or loaded into: the authored definition the header
/// keys, the instance its draws are seeded for, the document it stands for, and the products chunks have produced so
/// far.</summary>
public sealed class CompiledWorldContext {
    internal WorldDrawSampler? DrawKeys { get; set; }
    private readonly Lazy<WorldDefinition> m_authored;

    /// <summary>Initializes a new instance of the <see cref="CompiledWorldContext"/> class.</summary>
    /// <param name="authored">The parsed, composed, undrawn definition.</param>
    /// <param name="instanceIdentity">The instance identity the draws are seeded for.</param>
    /// <param name="sourceName">The origin echoed in refusals.</param>
    /// <param name="documentPath">The full path of the document a boot loads, which a chunk's references to files
    /// beside it resolve against, or <see langword="null"/> when there is none.</param>
    public CompiledWorldContext(WorldDefinition authored, string instanceIdentity, string sourceName, string? documentPath = null) {
        ArgumentNullException.ThrowIfNull(argument: authored);

        m_authored = new Lazy<WorldDefinition>(value: authored);
        DocumentDirectory = authored.DocumentDirectory;
        DocumentPath = documentPath;
        InstanceIdentity = instanceIdentity;
        SourceName = sourceName;
    }
    /// <summary>Initializes a new instance of the <see cref="CompiledWorldContext"/> class whose authored definition is
    /// parsed only when a chunk derives from it: a boot that keeps every chunk never parses it.</summary>
    /// <param name="authored">Parses the composed, undrawn definition; called at most once.</param>
    /// <param name="documentDirectory">The directory the authored definition's relative paths resolve beside.</param>
    /// <param name="instanceIdentity">The instance identity the draws are seeded for.</param>
    /// <param name="sourceName">The origin echoed in refusals.</param>
    /// <param name="documentPath">The full path of the document a boot loads, or <see langword="null"/> when there is
    /// none.</param>
    public CompiledWorldContext(Func<WorldDefinition> authored, string? documentDirectory, string instanceIdentity, string sourceName, string? documentPath = null) {
        ArgumentNullException.ThrowIfNull(argument: authored);

        m_authored = new Lazy<WorldDefinition>(valueFactory: authored, mode: LazyThreadSafetyMode.ExecutionAndPublication);
        DocumentDirectory = documentDirectory;
        DocumentPath = documentPath;
        InstanceIdentity = instanceIdentity;
        SourceName = sourceName;
    }

    /// <summary>Gets the parsed, composed, undrawn definition, parsing it on first read when it was deferred.</summary>
    public WorldDefinition Authored => m_authored.Value;
    /// <summary>Gets whether <see cref="Authored"/> has been parsed or was given.</summary>
    public bool AuthoredRead => m_authored.IsValueCreated;
    /// <summary>Gets the directory the authored definition's relative paths resolve beside
    /// (<see cref="WorldDefinition.DocumentDirectory"/>), or <see langword="null"/> for one that came from no file.</summary>
    public string? DocumentDirectory { get; }
    /// <summary>Gets the full path of the document a boot loads, which a chunk's references to files beside it resolve
    /// against, or <see langword="null"/> when there is none.</summary>
    public string? DocumentPath { get; }
    /// <summary>Gets the drawn, resolved definition, or <see langword="null"/> until the <c>DEFN</c> chunk has been
    /// derived or loaded.</summary>
    public WorldDefinition? Drawn { get; set; }
    /// <summary>Gets the instance identity the draws are seeded for.</summary>
    public string InstanceIdentity { get; }
    /// <summary>Gets the origin echoed in refusals.</summary>
    public string SourceName { get; }

    /// <summary>Returns the drawn definition a chunk after <c>DEFN</c> derives from.</summary>
    /// <returns>The drawn definition.</returns>
    /// <exception cref="InvalidOperationException">No <c>DEFN</c> chunk has been derived or loaded.</exception>
    public WorldDefinition RequireDrawn() =>
        (Drawn ?? throw new InvalidOperationException(message: "a compiled-world chunk read the drawn definition before DEFN produced it"));
}
/// <summary>
/// The derivations a compiled world stores, in the order they derive and load. <c>DEFN</c> is always first, so the drawn
/// definition is in the context before any later chunk runs; a chunk that reads an earlier chunk's product names it in
/// <see cref="ICompiledWorldChunk.DependsOn"/>. A package adds its chunk with <see cref="With"/>; the container and the
/// header do not change.
/// </summary>
public sealed class CompiledWorldChunks : IReadOnlyList<ICompiledWorldChunk> {
    private readonly ICompiledWorldChunk[] m_chunks;
    private readonly Lazy<CodeIdentity> m_code;

    private CompiledWorldChunks(ICompiledWorldChunk[] chunks) {
        m_chunks = chunks;
        m_code = new Lazy<CodeIdentity>(valueFactory: () => CodeIdentity.Of(directory: AppContext.BaseDirectory,
            roots: [.. m_chunks.SelectMany(selector: ProducerRoots).Distinct(),
                (typeof(WorldDefinitionValidator).Assembly.GetName().Name!, typeof(WorldDefinitionValidator).FullName!, nameof(WorldDefinitionValidator.ProveSections))],
            stopTypes: new HashSet<string>(collection: [typeof(CompiledWorld).FullName!, typeof(CompiledWorldChunks).FullName!, typeof(CodeClosure).FullName!, typeof(CodeIdentity).FullName!, typeof(WorldCacheIdentity).FullName!], comparer: StringComparer.Ordinal),
            neutralHidden: WorldCacheIdentity.Members));
    }

    private static IEnumerable<(string Assembly, string Type, string? Method)> ProducerRoots(ICompiledWorldChunk chunk) {
        var type = chunk.GetType();
        var initializers = new List<System.Reflection.MethodBase>();
        for (var initializing = type; initializing is not null; initializing = initializing.BaseType) {
            if (initializing.TypeInitializer is { } initializer) { initializers.Add(item: initializer); }
        }
        var methods = type.GetInterfaceMap(interfaceType: typeof(ICompiledWorldChunk)).TargetMethods.Cast<System.Reflection.MethodBase>()
            .Concat(second: type.GetConstructors(bindingAttr: System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
            .Concat(second: initializers);
        foreach (var method in methods) {
            var owner = method.DeclaringType!;
            yield return (owner.Assembly.GetName().Name!, owner.FullName!, method.Name);
        }
    }

    /// <summary>Gets the code and layouts deriving this registry's chunks. Each producer's contract methods,
    /// constructors and type initializer are roots; unrelated helpers join only when those entries reach them.</summary>
    public CodeClosure Code => m_code.Value.Closure;

    /// <summary>Gets the deriving code identity, including hot-reload updates to types its closure reads. A process of a
    /// build an earlier process walked reads the closure's hash back (<see cref="CodeIdentity"/>) and walks nothing.</summary>
    public string EngineBuild => AssetContentHash.OfText(text: $"{m_code.Value.Hash:x32}\n{Puck.Abstractions.CodeRevision.AppliedTo(reads: m_code.Value.Reads)}").ToString();

    /// <summary>Gets the standard derivations: <see cref="DefinitionChunk"/>, <see cref="AssetChunk"/> and <see cref="CurvatureChunk"/>.</summary>
    public static CompiledWorldChunks Standard { get; } = new(chunks: [DefinitionChunk.Instance, AssetChunk.Instance, CurvatureChunk.Instance]);
    /// <inheritdoc/>
    public int Count => m_chunks.Length;

    /// <inheritdoc/>
    public ICompiledWorldChunk this[int index] => m_chunks[index];

    /// <inheritdoc/>
    public IEnumerator<ICompiledWorldChunk> GetEnumerator() =>
        ((IEnumerable<ICompiledWorldChunk>)m_chunks).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() =>
        GetEnumerator();

    /// <summary>Checks a stored chunk against its derivation: every input it recorded still reads as recorded.</summary>
    /// <param name="chunk">The derivation.</param>
    /// <param name="stored">The stored chunk carrying the derivation's code.</param>
    /// <param name="context">The world the stored chunk would load into.</param>
    /// <returns><see langword="true"/> when the stored chunk still holds.</returns>
    public static bool Holds(ICompiledWorldChunk chunk, ContainerChunk stored, CompiledWorldContext context) {
        ArgumentNullException.ThrowIfNull(argument: chunk);
        ArgumentNullException.ThrowIfNull(argument: stored);

        foreach (var input in stored.Inputs) {
            if (chunk.ReadInput(context: context, name: input.Name) != input.Hash) {
                return false;
            }
        }

        return true;
    }
    /// <summary>Derives one chunk fresh into the container form it is stored in, counting the derivation.</summary>
    /// <param name="chunk">The derivation.</param>
    /// <param name="context">The world being compiled.</param>
    /// <param name="derived">The stored form, or <see langword="null"/> on refusal.</param>
    /// <param name="reason">The named refusal, or empty on success.</param>
    /// <returns><see langword="true"/> when the chunk derived.</returns>
    public bool TryDerive(ICompiledWorldChunk chunk, CompiledWorldContext context,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out ContainerChunk? derived, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: chunk);
        derived = null;

        if (!chunk.TryDerive(
            context: context,
            product: out var product,
            reason: out reason
        )) {
            return false;
        }

        WorldBootWork.Count(kind: WorldBootWork.ChunkDerivations);
        derived = new ContainerChunk(
            code: chunk.Code,
            inputs: product.Inputs,
            payload: product.Payload,
            version: 0
        );
        return true;
    }
    /// <summary>Returns these derivations with <paramref name="chunk"/> appended.</summary>
    /// <param name="chunk">The derivation to add; it derives after every derivation already here.</param>
    /// <returns>The extended set.</returns>
    /// <exception cref="ArgumentException">A derivation here already carries the code, or the chunk depends on a code
    /// no derivation here carries.</exception>
    public CompiledWorldChunks With(ICompiledWorldChunk chunk) {
        ArgumentNullException.ThrowIfNull(argument: chunk);

        if (m_chunks.Any(predicate: existing => (existing.Code == chunk.Code))) {
            throw new ArgumentException(
                message: $"a compiled world already derives chunk '{chunk.Code}'.",
                paramName: nameof(chunk)
            );
        }

        foreach (var dependency in chunk.DependsOn) {
            if (!m_chunks.Any(predicate: existing => (existing.Code == dependency))) {
                throw new ArgumentException(
                    message: $"chunk '{chunk.Code}' depends on '{dependency}', which no earlier derivation carries.",
                    paramName: nameof(chunk)
                );
            }
        }

        return new CompiledWorldChunks(chunks: [.. m_chunks, chunk]);
    }
}
/// <summary>The <c>DEFN</c> chunk stores the resolved definition as compact canonical JSON. When the world
/// declares private draws, it stores the undrawn source so the loading authority performs its own first fills.
/// Its only input is the definition identified by the header.</summary>
public sealed class DefinitionChunk : ICompiledWorldChunk {
    private DefinitionChunk() { }

    /// <summary>Gets the one instance.</summary>
    public static DefinitionChunk Instance { get; } = new();
    /// <inheritdoc/>
    public ChunkCode Code { get; } = ChunkCode.Parse(text: "DEFN");
    /// <inheritdoc/>
    public IReadOnlyList<ChunkCode> DependsOn => [];
    /// <inheritdoc/>
    public AssetContentHash? ReadInput(CompiledWorldContext context, string name) => null;
    /// <inheritdoc/>
    public bool TryDerive(CompiledWorldContext context, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out CompiledWorldProduct? product, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: context);
        product = null;

        if (!WorldDefinitionLoader.TryDraw(
            keys: context.DrawKeys,
            definition: context.Authored,
            drawn: out var drawn,
            instanceIdentity: context.InstanceIdentity,
            reason: out reason,
            sourceName: context.SourceName
        )) {
            return false;
        }

        context.Drawn = (drawn with { DocumentDirectory = context.DocumentDirectory });
        // The draw above is the preparation work the edit reader tracks. Writing its result to
        // the cache visits unrelated members too, including a title or description.
        using var writing = WorldDocumentReads.Unrecorded();
        product = new CompiledWorldProduct(
            Inputs: [],
            // A compiled product can ship to players. Private first fills belong to the loading authority.
            Payload: WorldDefinitionSerialization.SerializeCompact(definition:
                context.Authored.AuthoredState.Any(row => row.Draw?.PrivateStream == true) ? context.Authored : drawn)
        );
        return true;
    }
    /// <inheritdoc/>
    public bool TryLoad(CompiledWorldContext context, ReadOnlyMemory<byte> payload, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: context);

        // Validate every byte, including strings skipped by a converter, without
        // transcoding the entire payload to UTF-16 and back before parsing.
        try {
            _ = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetCharCount(payload.Span);
        } catch (DecoderFallbackException exception) {
            reason = $"its definition is not UTF-8: {exception.Message}";
            return false;
        }

        if (!WorldDefinitionFileSource.TryParseCompiledDocument(
            definition: out var drawn,
            utf8: payload,
            reason: out reason,
            sourceName: context.SourceName
        )) {
            return false;
        }

        if (drawn!.AuthoredState.Any(row => row.Draw?.PrivateStream == true)) {
            if (!WorldDefinitionLoader.TryDraw(drawn, context.SourceName, context.InstanceIdentity, out var installed, out reason, context.DrawKeys)) { return false; }
            context.Drawn = installed with { DocumentDirectory = context.DocumentDirectory };
            return true;
        }
        if (!WorldStateDocumentValues.TryResolve(
            definition: drawn!,
            reason: out var referenceReason,
            resolved: out var referenced
        )) {
            reason = $"{context.SourceName} could not resolve a state reference in its compiled definition: {referenceReason}";
            return false;
        }

        context.Drawn = (referenced with { DocumentDirectory = context.DocumentDirectory });
        return true;
    }
}
/// <summary>The <c>ASST</c> chunk: the content hash of every asset file the definition's asset rows read
/// (<see cref="WorldAssetRowLoader.Rows"/>). Draws never touch asset rows, so it reads the authored definition the
/// header keys and depends on no earlier chunk. Each distinct source is an input keyed by its authored spelling, read
/// beside the document (<see cref="WorldDefinition.DocumentDirectory"/>), so an edited, added, or removed asset file
/// re-derives the chunk while the document and its assets stay movable together. The payload lists, in ordinal order of family then name,
/// each row's family, name, and source, a presence byte, and the file's 64-bit content hash when present.</summary>
public sealed class AssetChunk : ICompiledWorldChunk {
    private const int MaximumTextBytes = 4096;

    private AssetChunk() { }

    /// <summary>Gets the one instance.</summary>
    public static AssetChunk Instance { get; } = new();
    /// <inheritdoc/>
    public ChunkCode Code { get; } = ChunkCode.Parse(text: "ASST");
    /// <inheritdoc/>
    public IReadOnlyList<ChunkCode> DependsOn => [];
    /// <inheritdoc/>
    public AssetContentHash? ReadInput(CompiledWorldContext context, string name) {
        ArgumentNullException.ThrowIfNull(argument: context);

        if (!WorldDocumentPaths.TryResolve(
            documentDirectory: context.DocumentDirectory,
            path: name,
            reason: out _,
            resolved: out var path
        )) {
            return null;
        }

        try {
            return (File.Exists(path: path)
                ? AssetContentHash.Compute(content: File.ReadAllBytes(path: path))
                : null);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return null;
        }
    }
    /// <inheritdoc/>
    public bool TryDerive(CompiledWorldContext context, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out CompiledWorldProduct? product, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: context);

        var rows = WorldAssetRowLoader.Rows(definition: context.Authored)
            .Order(comparer: Comparer<(string Family, string Name, string Source)>.Create(comparison: static (left, right) => {
                var family = string.CompareOrdinal(strA: left.Family, strB: right.Family);

                return ((family != 0)
                    ? family
                    : string.CompareOrdinal(strA: left.Name, strB: right.Name));
            }))
            .ToArray();
        var hashes = new SortedDictionary<string, AssetContentHash?>(comparer: StringComparer.Ordinal);
        var writer = new ArrayBufferWriter<byte>();

        writer.WriteVarUInt(value: checked((uint)rows.Length));

        foreach (var (family, name, source) in rows) {
            if (!hashes.TryGetValue(
                key: source,
                value: out var hash
            )) {
                hash = ReadInput(context: context, name: source);
                hashes.Add(
                    key: source,
                    value: hash
                );
            }

            writer.WriteText(value: family);
            writer.WriteText(value: name);
            writer.WriteText(value: source);

            if (hash is { } present) {
                writer.WriteByte(value: 1);
                writer.WriteUInt64(value: present.Value);
            } else {
                writer.WriteByte(value: 0);
            }
        }

        product = new CompiledWorldProduct(
            Inputs: [.. hashes.Select(selector: static pair => new ChunkInput(
                Hash: pair.Value,
                Name: pair.Key
            ))],
            Payload: writer.WrittenSpan.ToArray()
        );
        reason = string.Empty;
        return true;
    }
    /// <inheritdoc/>
    public bool TryLoad(CompiledWorldContext context, ReadOnlyMemory<byte> payload, out string reason) {
        try {
            var reader = new CanonicalBinaryReader(content: payload.Span);
            var count = reader.ReadBoundedInt(maximum: payload.Length);

            for (var index = 0; (index < count); ++index) {
                _ = reader.ReadText(maximumByteCount: MaximumTextBytes);
                _ = reader.ReadText(maximumByteCount: MaximumTextBytes);
                _ = reader.ReadText(maximumByteCount: MaximumTextBytes);

                switch (reader.ReadByte()) {
                    case 0:
                        break;
                    case 1:
                        _ = reader.ReadUInt64();
                        break;
                    default:
                        throw new InvalidDataException(message: "an asset's presence byte is invalid");
                }
            }

            reader.ExpectEnd();
        } catch (InvalidDataException exception) {
            reason = exception.Message;
            return false;
        }

        reason = string.Empty;
        return true;
    }
}
