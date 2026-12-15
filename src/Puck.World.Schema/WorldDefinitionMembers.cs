using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Puck.Abstractions;
using Puck.Abstractions.Documents;
using Puck.Abstractions.Memory;
using Puck.Assets;

namespace Puck.World;

/// <summary>A definition's revision pin is a digest over the names and compact canonical digests of its
/// present members. A delta between definitions parses only the members whose digests moved.</summary>
/// <remarks>Hash immutable model values directly into a reusable block. Retain already delivered bytes, but
/// materialize a model member's bytes only for an actual fetch or edit. Unchanged members share their
/// measurement across revisions.</remarks>
public sealed class WorldDefinitionMembers {
    [SideTable(reason: "streams document members to pin them and is read by no product build")]
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldDefinition, WorldDefinitionMembers> Held = new();

    /// <summary>The JSON name of the root member holding the state section.</summary>
    public const string StateMemberName = "state";

    private readonly Dictionary<string, Member> m_members;

    /// <summary>One root member and its compact canonical measurement.</summary>
    public readonly struct Member {
        private readonly ReadOnlyMemory<byte> m_bytes;
        private readonly object? m_model;
        private readonly JsonTypeInfo? m_type;

        /// <summary>Gets the JSON property name.</summary>
        public string Name { get; }
        /// <summary>Gets the number of compact UTF-8 bytes.</summary>
        public int Length { get; }
        /// <summary>Gets the content pin's hexadecimal digest.</summary>
        public string Digest { get; }
        /// <summary>Gets the contiguous bytes for a recipient that needs this payload.</summary>
        public ReadOnlyMemory<byte> Value => m_type is null ? m_bytes : CanonicalJsonDocument.SerializeCompact(m_model, m_type);

        internal Member(string name, int length, string digest, object? model, JsonTypeInfo? type, ReadOnlyMemory<byte> bytes = default) {
            Name = name;
            Length = length;
            Digest = digest;
            m_model = model;
            m_type = type;
            m_bytes = bytes;
        }

        /// <summary>Returns a member measured from its delivered bytes.</summary>
        public static Member Of(string name, ReadOnlyMemory<byte> value) =>
            new(name, value.Length, ContentPin.Compute(value.Span).Hex, null, null, value);

        internal void WriteTo(Utf8JsonWriter writer) {
            if (m_type is null) {
                writer.WriteRawValue(m_bytes.Span, skipInputValidation: true);
                return;
            }
            using var output = new OwnedBufferWriter<byte>();
            CanonicalJsonDocument.SerializeCompact(output, m_model, m_type);
            writer.WriteRawValue(output.WrittenSpan, skipInputValidation: true);
        }

        /// <summary>Parses the member's value.</summary>
        public JsonNode? Tree() {
            if (m_type is null) { return JsonNode.Parse(m_bytes.Span); }
            using var output = new OwnedBufferWriter<byte>();
            CanonicalJsonDocument.SerializeCompact(output, m_model, m_type);
            return JsonNode.Parse(output.WrittenSpan);
        }
    }

    // A compiled-world header keys the entire indented document, including the LF.
    // Its hash must stay distinct from the compact per-member revision pin.
    internal static AssetContentHash CanonicalHash(WorldDefinition definition) {
        using var sink = new Measurement();
        CanonicalJsonDocument.WriteDocument(sink, definition, WorldJsonContext.Default.WorldDefinition);
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        sink.Finish(digest);
        return AssetContentHash.FromDigest(digest);
    }

    private sealed class Measurement : IBufferWriter<byte>, IDisposable {
        private readonly IncrementalHash m_hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly OwnedBuffer<byte> m_block = new(allocator: null);
        private int m_length;

        public Member Measure(string name, object? value, JsonTypeInfo type) {
            m_length = 0;
            CanonicalJsonDocument.SerializeCompact(this, value, type);
            Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
            Finish(digest);
            return new Member(name, m_length, ContentPin.FromDigest(digest).Hex, value, type);
        }

        public void Finish(Span<byte> digest) => m_hash.GetHashAndReset(digest);

        public void Advance(int count) {
            m_hash.AppendData(m_block.AsSpan(0, count));
            m_length = checked(m_length + count);
        }

        public Memory<byte> GetMemory(int sizeHint = 0) {
            ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
            // Utf8JsonWriter may request one contiguous token larger than a block.
            if (m_block.Length == 0 || m_block.Length < sizeHint) {
                m_block.Resize(Math.Max(16384, sizeHint), clear: false, preserve: false);
            }
            return m_block.Memory;
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

        public void Dispose() {
            m_block.Dispose();
            m_hash.Dispose();
        }
    }

    private WorldDefinitionMembers(IEnumerable<Member> members) {
        m_members = new Dictionary<string, Member>(comparer: StringComparer.Ordinal);
        foreach (var member in members) { m_members[member.Name] = member; }
        Span<byte> hash = stackalloc byte[Sha256Digest.SizeInBytes];
        WorldDefinitionFileSource.HashLengthPrefixedParts(
            m_members.Values.OrderBy(keySelector: static member => member.Name, comparer: StringComparer.Ordinal)
                .SelectMany(selector: static member => new[] { Encoding.UTF8.GetBytes(s: member.Name), Encoding.UTF8.GetBytes(s: member.Digest) }),
            hash);
        Digest = Sha256Digest.Of(hash);
        Pin = AssetContentHash.FromDigest(hash).ToString();
    }

    /// <summary>Gets the revision pin over every present member's name and digest, in ordinal name order, so
    /// it depends on what the document holds and never on the order its members were sliced in.</summary>
    public string Pin { get; }
    internal Sha256Digest Digest { get; }
    /// <summary>Gets the present members, in no particular order.</summary>
    public IReadOnlyCollection<Member> Members => m_members.Values;

    /// <summary>Returns the definition's members, measuring their canonical form the first
    /// time and keeping them beside the definition after.</summary>
    /// <param name="definition">The definition.</param>
    /// <returns>Its members.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldDefinitionMembers Of(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return Held.GetValue(key: definition, derive: static definition => Measure(definition, null, out _));
    }

    // The root serializer supplies names, visibility and declared types. A value that stands keeps its previous
    // canonical bytes, including the computed shade table and individual extension members.
    internal static WorldDefinitionMembers Of(WorldDefinition definition, WorldDefinition? previous, out long written) {
        written = 0;
        if (Held.TryGetValue(definition, out var cached)) { return cached; }
        var refreshed = Measure(definition, previous, out written);
        Held.AddOrUpdate(definition, refreshed);
        return refreshed;
    }

    private static WorldDefinitionMembers Measure(WorldDefinition definition, WorldDefinition? previous, out long written) {
        written = 0;
        using var sink = new Measurement();
        var held = previous is null ? null : Of(previous);
        var type = WorldJsonContext.Default.WorldDefinition;
        var members = new List<Member>(type.Properties.Count);

        foreach (var property in type.Properties) {
            if (property.IsExtensionData || (property.Get is not { } get)) { continue; }
            var next = get(definition);

            if (property.ShouldSerialize?.Invoke(definition, next) == false) { continue; }
            var old = previous is null ? null : get(previous);
            if (held is not null && SameValue(old, next) && held.TryGet(property.Name, out var member)) {
                members.Add(member);
            } else {
                member = sink.Measure(property.Name, next, type.Options.GetTypeInfo(property.PropertyType));

                written += member.Length;
                members.Add(member);
            }
        }
        if (definition.Extensions is { } extensions) {
            var old = previous?.Extensions;

            foreach (var (name, value) in extensions) {
                if (held is not null && (old is not null) && old.TryGetValue(name, out var prior) && prior.Equals(value) && held.TryGet(name, out var member)) {
                    members.Add(member);
                } else {
                    member = sink.Measure(name, value, type.Options.GetTypeInfo(typeof(JsonElement)));

                    written += member.Length;
                    members.Add(member);
                }
            }
        }
        return new WorldDefinitionMembers(members);

        static bool SameValue(object? old, object? next) =>
            ReferenceEquals(old, next) || ((old is string or ValueType) && old.Equals(next));
    }
    /// <summary>Returns whether a root member name is one of the document model's members; any other name is an
    /// extension member (<see cref="WorldDefinition.Extensions"/>: a <c>_</c> comment or a <c>$</c> key), whose value is
    /// its <see cref="JsonElement"/>.</summary>
    /// <param name="name">The member's JSON name.</param>
    /// <returns><see langword="true"/> for a model member.</returns>
    public static bool IsModelMember(string name) => (WorldDocumentWalker.MemberType(name: name, owner: typeof(WorldDefinition)) is not null);
    /// <summary>Reads one root member's typed value as the member's bytes hold it: a model member through
    /// <see cref="WorldDocumentWalker.ReadMember"/>, an extension member as its <see cref="JsonElement"/>. The one read
    /// every member-wise change takes, so a document carrying extension members slices, deltas and reassembles like any
    /// other, and a value carried from one definition into another is what reading its slice gives.</summary>
    /// <remarks>A state row a preview sampler drew from a private stream serializes as the input it was installed from
    /// (the serializer writes <see cref="WorldStateRow.InstallationInput"/>), so the state member reads with each such row
    /// as that input: a change never carries a preview's words into another document.</remarks>
    /// <param name="definition">The definition.</param>
    /// <param name="name">The member's JSON name.</param>
    /// <returns>The value, or <see langword="null"/> when the definition does not hold it.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static object? Value(WorldDefinition definition, string name) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: name);

        if (!IsModelMember(name: name)) {
            return (((definition.Extensions is { } extensions) && extensions.TryGetValue(key: name, value: out var element)) ? element : null);
        }

        var value = WorldDocumentWalker.ReadMember(name: name, root: definition);

        if ((value is WorldStateSection { World: { } rows } state) && rows.Any(predicate: static row => !ReferenceEquals(objA: row.InstallationInput, objB: row))) {
            return (state with { World = [.. rows.Select(selector: static row => row.InstallationInput)] });
        }
        return value;
    }
    /// <summary>Returns whether the definition holds a member, and its slice.</summary>
    /// <param name="name">The member's JSON name.</param>
    /// <param name="member">The member's slice.</param>
    /// <returns>Whether the member is present.</returns>
    public bool TryGet(string name, out Member member) => m_members.TryGetValue(key: name, value: out member);

    /// <summary>Returns <paramref name="basis"/> with each named member replaced by the value its bytes hold (a
    /// <see langword="null"/> value removes the member), holding the result beside the slices it was built from:
    /// <paramref name="basis"/>'s for every member left alone and the given bytes for each replaced one.</summary>
    /// <remarks>Each replaced value is read with its declared type and then shares, through
    /// <see cref="WorldDocumentWalker.Share{T}"/>, every member and keyed row of <paramref name="basis"/>'s value the
    /// change leaves equal, so a product kept by a row's identity carries over. A replaced <c>state</c> section is set
    /// through <see cref="WorldDefinition.WithStateSection"/>, which keeps a compatible compiled state catalog. State
    /// references in the replaced values are resolved (<see cref="WorldStateDocumentValues"/>) as a parse resolves
    /// them.</remarks>
    /// <param name="basis">The definition the members are replaced in.</param>
    /// <param name="replacements">Each member's JSON name and its new value's compact canonical bytes, or
    /// <see langword="null"/> to remove it.</param>
    /// <param name="documentDirectory">The directory the result's relative paths resolve beside.</param>
    /// <param name="basisTrees">The tree of each replaced member's value in <paramref name="basis"/>, as
    /// <see cref="Write"/> writes it, for a caller that already holds them; a member absent here is read from
    /// <paramref name="basis"/>'s slices, or written afresh when it has none.</param>
    /// <param name="context">The reader each replaced value is read through: <see cref="WorldJsonContext.Untrusted"/>
    /// for bytes another process sent; <see langword="null"/> reads an author's own bytes.</param>
    /// <returns>The replaced definition.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidDataException">A value does not read as its member's type, or a state reference in it
    /// does not resolve.</exception>
    public static WorldDefinition Replace(WorldDefinition basis, IReadOnlyList<(string Name, ReadOnlyMemory<byte>? Value)> replacements, string? documentDirectory,
        IReadOnlyDictionary<string, JsonNode?>? basisTrees = null, WorldJsonContext? context = null) {
        ArgumentNullException.ThrowIfNull(argument: basis);
        ArgumentNullException.ThrowIfNull(argument: replacements);

        if (replacements.Count == 0) {
            return (string.Equals(a: basis.DocumentDirectory, b: documentDirectory, comparisonType: StringComparison.Ordinal) ? basis : (basis with { DocumentDirectory = documentDirectory }));
        }

        // Slices are kept for the result only when the basis's are, so a held table always covers every member.
        var held = (Held.TryGetValue(key: basis, value: out var members) ? members : null);
        var values = new Dictionary<string, object?>(comparer: StringComparer.Ordinal);
        var shares = new Dictionary<string, (object Read, object Basis, JsonNode BasisTree, JsonNode Tree, JsonNode Patch)>(comparer: StringComparer.Ordinal);
        var slices = new Dictionary<string, Member>(comparer: StringComparer.Ordinal);

        foreach (var member in (held?.Members ?? [])) { slices[member.Name] = member; }
        foreach (var (name, value) in replacements) {
            var current = Value(definition: basis, name: name);

            if (value is not { } bytes) {
                values[name] = null;
                _ = slices.Remove(key: name);
                continue;
            }

            var tree = JsonNode.Parse(utf8Json: bytes.Span)!;
            var before = (((basisTrees is not null) && basisTrees.TryGetValue(key: name, value: out var given))
                ? given
                : ((held is not null) ? (held.TryGet(name: name, member: out var slice) ? slice.Tree() : null) : Write(name: name, value: current)));

            slices[name] = Member.Of(name: name, value: bytes);
            // A value equal to the basis's is the basis's own instance.
            if ((before is not null) && (current is not null) && Puck.Abstractions.Documents.OrderedJson.Equals(left: before, right: tree)) {
                values[name] = current;
                continue;
            }

            var read = Read(context: context, name: name, value: bytes.Span);

            var patch = ((before is null) ? null : WorldDocumentBasis.DiffValue(basis: before, target: tree));

            values[name] = ShareValue(name: name, value: read, basis: current, valueTree: tree, basisTree: before, patch: patch);
            if (!ReferenceEquals(objA: values[name], objB: read)) { shares[name] = (read!, current!, before!, tree, patch!); }
        }

        var replaced = Assemble(basis: basis, documentDirectory: documentDirectory, values: new Dictionary<string, object?>(dictionary: values, comparer: StringComparer.Ordinal));
        // Only what was read here is resolved, against the assembled document's shades and state: every other member,
        // and every row a replaced member shares with the basis, is the basis's own, resolved (or bound live) as the
        // basis holds it. A shared value is resolved as read and then shared again, because resolving gives each row
        // holding a reference a new instance, and a row the change left alone must stay the basis's.
        var rebound = new Dictionary<string, object?>(comparer: StringComparer.Ordinal);

        foreach (var (name, value) in values) {
            // An extension member is JSON the author keeps, with no state reference to resolve.
            if ((value is null) || !IsModelMember(name: name) || ReferenceEquals(objA: value, objB: WorldDocumentWalker.ReadMember(name: name, root: basis))) { continue; }

            var shared = shares.TryGetValue(key: name, value: out var share);

            if (!WorldStateDocumentValues.TryResolveGraph(graph: (shared ? share.Read : value), reason: out var reason, resolved: out var resolved, source: replaced)) {
                throw new InvalidDataException(message: reason);
            }
            if (shared) {
                resolved = WorldDocumentWalker.Share(basis: share.Basis, basisTree: share.BasisTree, patch: share.Patch, value: resolved, valueTree: share.Tree);
            }
            if (!ReferenceEquals(objA: resolved, objB: value)) { rebound[name] = resolved; }
        }
        if (rebound.Count > 0) { replaced = Assemble(basis: replaced, documentDirectory: documentDirectory, values: rebound); }
        if (held is not null) { Held.AddOrUpdate(key: replaced, value: new WorldDefinitionMembers(members: slices.Values)); }
        return replaced;
    }
    /// <summary>Returns <paramref name="next"/> as a document built from <paramref name="basis"/>: every root member whose
    /// bytes the two hold alike is <paramref name="basis"/>'s own instance, and in each other member every member and
    /// keyed row the change leaves equal is (<see cref="WorldDocumentWalker.Share{T}"/>), so a product kept by a row's
    /// identity carries over and an instance that differs from <paramref name="basis"/>'s is a change.</summary>
    /// <remarks>The result is held beside <paramref name="next"/>'s slices, which it serializes to.</remarks>
    /// <param name="basis">The document whose instances are kept.</param>
    /// <param name="next">The document whose content the result holds.</param>
    /// <param name="patchOf">Returns a changed member's patch from its name, <paramref name="basis"/>'s tree (or
    /// <see langword="null"/> when <paramref name="basis"/> lacks it) and <paramref name="next"/>'s tree, naming every
    /// path the two trees differ at; <see langword="null"/> takes <see cref="WorldDocumentBasis.DiffValue"/>.</param>
    /// <param name="patch">The object each changed member's patch is written into (a <see langword="null"/> entry for a
    /// member <paramref name="next"/> lacks), or <see langword="null"/>.</param>
    /// <param name="keyedReload">For a reload, prove unchanged keyed rows by canonical bytes and use
    /// <paramref name="patchOf"/> for members that cannot be cut by row.</param>
    /// <returns>The shared document, which holds <paramref name="next"/>'s content and directory.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="basis"/> or <paramref name="next"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">A value on a path to a change cannot be copied.</exception>
    public static WorldDefinition ShareUnchanged(WorldDefinition basis, WorldDefinition next, Func<string, JsonNode?, JsonNode?, JsonNode?>? patchOf = null, JsonObject? patch = null, bool keyedReload = false) {
        ArgumentNullException.ThrowIfNull(argument: basis);
        ArgumentNullException.ThrowIfNull(argument: next);

        patchOf ??= static (_, basisTree, target) => ((basisTree is null) ? target : WorldDocumentBasis.DiffValue(basis: basisTree, target: target));

        var before = Of(definition: basis);
        var after = Of(next, basis, out _);
        var shared = new Dictionary<string, object?>(comparer: StringComparer.Ordinal);

        foreach (var member in after.Members) {
            if (before.TryGet(name: member.Name, member: out var held) && string.Equals(a: held.Digest, b: member.Digest, comparisonType: StringComparison.Ordinal)) { continue; }

            var previous = Value(basis, member.Name);
            var value = Value(next, member.Name);
            var rows = keyedReload ? WorldDocumentWalker.DiffReloadRows(member.Name, previous, value) : null;
            var basisTree = rows?.Before ?? (before.TryGet(member.Name, out held) ? held.Tree() : null);
            var target = rows?.After ?? member.Tree();
            var delta = rows?.Patch ?? patchOf(member.Name, basisTree, target);

            if (patch is not null) { patch[member.Name] = delta; }
            shared[member.Name] = ShareValue(member.Name, value, previous, target, basisTree, delta);
        }
        foreach (var member in before.Members) {
            if (!after.TryGet(name: member.Name, member: out _)) {
                if (patch is not null) { patch[member.Name] = null; }
                shared[member.Name] = null;
            }
        }
        var revision = With(basis: basis, documentDirectory: next.DocumentDirectory, slices: after, values: shared);
        if (keyedReload) { WorldEditSource.Carry(next, revision); }
        return revision;
    }

    /// <summary>Shares the unchanged children of a single decoded root member with the installed member.</summary>
    /// <typeparam name="T">The member type.</typeparam>
    /// <param name="name">The member's JSON name.</param>
    /// <param name="basis">The installed member, if present.</param>
    /// <param name="value">The decoded replacement.</param>
    /// <returns>The replacement holding the installed instances of its unchanged children.</returns>
    public static T ShareUnchangedMember<T>(string name, T? basis, T value) where T : class {
        if ((basis is null) || ReferenceEquals(basis, value)) { return value; }
        var before = Write(name, basis);
        var after = Write(name, value);

        if (OrderedJson.Equals(before, after)) { return basis; }
        return (T)ShareValue(name, value, basis, after, before, WorldDocumentBasis.DiffValue(before, after))!;
    }
    // One member's value with every member and keyed row the patch leaves equal taken from the basis's value; the value
    // itself when either side is absent, the member is an extension member, or nothing could be shared.
    private static object? ShareValue(string name, object? value, object? basis, JsonNode? valueTree, JsonNode? basisTree, JsonNode? patch) =>
        (((value is not null) && (basis is not null) && (valueTree is not null) && (basisTree is not null) && (patch is not null) && IsModelMember(name: name))
            ? WorldDocumentWalker.Share(basis: basis, basisTree: basisTree, patch: patch, value: value, valueTree: valueTree)
            : value);

    /// <summary>Applies an overlay patch of root members to a definition: each member the patch names merged from its
    /// delta, every other member <paramref name="previous"/>'s own instance.</summary>
    /// <remarks>A member's delta is applied row by row where its shape allows (<see cref="WorldDocumentWalker"/>'s keyed
    /// replay): every keyed row the delta leaves alone stays <paramref name="previous"/>'s instance, and only the rows it
    /// names are written, merged and read again, so the work follows the edit rather than the document. Any other delta
    /// merges its member whole and shares unchanged rows through <see cref="Replace"/>. Rows read again are resolved
    /// against the patched document. <see cref="WorldBootWork.PatchRowsRead"/> counts the rows read.</remarks>
    /// <param name="previous">The definition the patch applies to.</param>
    /// <param name="patch">Each root member's delta, or <see langword="null"/> to remove it.</param>
    /// <param name="documentDirectory">The directory the result's relative paths resolve beside.</param>
    /// <returns>The patched definition.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="previous"/> or <paramref name="patch"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="InvalidDataException">A member's delta does not merge, its value does not read, or a state
    /// reference in it does not resolve.</exception>
    public static WorldDefinition ApplyPatch(WorldDefinition previous, JsonObject patch, string? documentDirectory) {
        ArgumentNullException.ThrowIfNull(argument: previous);
        ArgumentNullException.ThrowIfNull(argument: patch);

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var pending = new Dictionary<string, Func<WorldDefinition, object?>>(StringComparer.Ordinal);
        var replacements = new List<(string Name, ReadOnlyMemory<byte>? Value)>();
        var trees = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);

        foreach (var (name, delta) in patch) {
            if (delta is null) { replacements.Add((name, null)); continue; }

            var current = Value(previous, name);
            if (IsModelMember(name) && ApplyRows(current, delta, name) is { } edit) {
                WorldBootWork.Count(WorldBootWork.PatchRowsRead, edit.Rows);
                if (ReferenceEquals(edit.Value, current)) { continue; }
                values.Add(name, edit.Value);
                if (edit.Resolve is { } resolve) { pending.Add(name, resolve); }
                continue;
            }

            var tree = Write(name, current);
            trees.Add(name, tree);
            if (!WorldDocumentBasis.TryMerge(new JsonObject { [name] = tree }, new JsonObject { [name] = delta.DeepClone() }, out var merged, out var reason)) {
                throw new InvalidDataException($"the member '{name}' does not merge: {reason}");
            }
            WorldBootWork.Count(WorldBootWork.PatchRowsRead, merged![name] switch {
                JsonArray rows => rows.Count,
                JsonObject members => members.Sum(static member => member.Value is JsonArray rows ? rows.Count : 0),
                _ => 0,
            });
            replacements.Add((name, merged[name] is { } value ? CanonicalJsonDocument.SerializeCompact(value) : null));
        }

        var patched = Replace(With(previous, values, documentDirectory), replacements, documentDirectory, trees);
        return (pending.Count == 0) ? patched : With(patched, pending.ToDictionary(pair => pair.Key, pair => pair.Value(patched), StringComparer.Ordinal), documentDirectory);
    }
    // A member's row-wise replay, or null where its delta needs the whole member: a shape the replay does not reproduce
    // gives null, and so does a delta the replay cannot read, which the whole-member merge then refuses by name.
    private static WorldDocumentWalker.ReloadEdit? ApplyRows(object? current, JsonNode delta, string name) {
        try {
            return WorldDocumentWalker.ApplyPatchRows(current, delta, $"$.{name}");
        } catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException or ArgumentException) {
            return null;
        }
    }

    /// <summary>Merges a reconstructed source delta over the live definition and records the change for undo.</summary>
    /// <remarks>Keyed merges retain live rows by identity and resolve only adopted rows. A value outside the keyed
    /// overlay vocabulary is merged as JSON and shares unchanged values through <see cref="Replace"/>.</remarks>
    /// <param name="previous">The preceding source revision.</param>
    /// <param name="next">The source revision reconstructed from <paramref name="patch"/>.</param>
    /// <param name="live">The definition to merge over.</param>
    /// <param name="patch">The patch between the source revisions.</param>
    /// <param name="patchOf">Produces a proved patch for a member merged as JSON.</param>
    /// <param name="conflicts">Receives the paths where the source won a conflict.</param>
    /// <param name="accepted">The patch that replays the accepted edit over the live definition.</param>
    /// <returns>The candidate to validate and install.</returns>
    public static WorldDefinition MergeReload(WorldDefinition previous, WorldDefinition next, WorldDefinition live, JsonObject patch,
        Func<string, JsonNode?, JsonNode?, JsonNode?> patchOf, ICollection<string> conflicts, out byte[] accepted) {
        var before = Of(previous);
        var after = Of(next);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var pending = new Dictionary<string, Func<WorldDefinition, object?>>(StringComparer.Ordinal);
        var merged = new List<(string Name, ReadOnlyMemory<byte>? Value)>();
        var liveTrees = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        var acceptedTree = new JsonObject();

        foreach (var (name, delta) in patch) {
            var prior = Value(previous, name);
            var current = Value(live, name);
            var target = Value(next, name);
            var path = $"$.{name}";
            var rows = delta is JsonArray or JsonObject ? WorldDocumentWalker.DiffReloadRows(name, prior, target) : null;
            var edit = rows is not null && OrderedJson.Equals(rows.Patch, delta)
                ? WorldDocumentWalker.MergeReloadRows(prior, current, target, rows.Before, rows.After, delta, path, conflicts)
                : null;
            // A wholesale replacement or a live list with a different identity scheme needs
            // the complete member. Never hand an abbreviated row to the general merge.
            JsonNode? priorTree = null, targetTree = null;
            if (edit is null) {
                priorTree = before.TryGet(name, out var priorMember) ? priorMember.Tree() : null;
                targetTree = after.TryGet(name, out var targetMember) ? targetMember.Tree() : null;
                edit = WorldDocumentWalker.MergeReloadRows(prior, current, target, priorTree, targetTree, delta, path, conflicts);
            }
            if (edit is not null) {
                WorldBootWork.Count(WorldBootWork.ReloadRowsMerged, edit.Rows);
                if (ReferenceEquals(current, edit.Value)) { continue; }
                values.Add(name, edit.Value);
                acceptedTree.Add(name, edit.Patch);
                if (edit.Resolve is { } resolve) { pending.Add(name, resolve); }
            } else if (ReferenceEquals(current, prior)) {
                if (OrderedJson.Equals(priorTree, targetTree)) { continue; }
                values.Add(name, ShareValue(name, target, current, targetTree, priorTree, delta));
                acceptedTree.Add(name, delta?.DeepClone());
            } else {
                var liveTree = Write(name, current);
                var three = WorldDocumentBasis.MergeThree(priorTree, liveTree, targetTree, path, conflicts, countReloadRows: true);
                if (OrderedJson.Equals(liveTree, three)) { continue; }
                liveTrees.Add(name, liveTree);
                merged.Add((name, three is null ? null : CanonicalJsonDocument.SerializeCompact(three)));
            }
        }

        var installed = Replace(With(live, values, next.DocumentDirectory), merged, next.DocumentDirectory, liveTrees);
        if (pending.Count > 0) {
            var resolved = pending.ToDictionary(pair => pair.Key, pair => pair.Value(installed), StringComparer.Ordinal);
            installed = With(installed, resolved, next.DocumentDirectory);
        }
        foreach (var (name, _) in merged) {
            var target = Write(name, Value(installed, name));
            if (!OrderedJson.Equals(liveTrees[name], target)) { acceptedTree.Add(name, patchOf(name, liveTrees[name], target)); }
        }
        accepted = CanonicalJsonDocument.SerializeCompact(acceptedTree);
        return installed;
    }

    /// <summary>Returns <paramref name="basis"/> with each named member holding a typed value already resolved, held
    /// beside <paramref name="slices"/> when given: the slices the result serializes to, which the caller vouches for
    /// (the values were read from, or share every row with, a document whose slices those are).</summary>
    /// <param name="basis">The definition the members are replaced in.</param>
    /// <param name="values">Each member's JSON name and the typed value it holds in the result.</param>
    /// <param name="documentDirectory">The directory the result's relative paths resolve beside.</param>
    /// <param name="slices">The result's member slices, or <see langword="null"/> to leave them to be cut when asked.</param>
    /// <returns>The replaced definition; <paramref name="basis"/> itself when nothing is replaced.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="basis"/> or <paramref name="values"/> is
    /// <see langword="null"/>.</exception>
    public static WorldDefinition With(WorldDefinition basis, IReadOnlyDictionary<string, object?> values, string? documentDirectory, WorldDefinitionMembers? slices = null) {
        ArgumentNullException.ThrowIfNull(argument: basis);
        ArgumentNullException.ThrowIfNull(argument: values);

        var replaced = Assemble(basis: basis, documentDirectory: documentDirectory, values: new Dictionary<string, object?>(collection: values, comparer: StringComparer.Ordinal));

        if ((slices is not null) && !ReferenceEquals(objA: replaced, objB: basis)) { Held.AddOrUpdate(key: replaced, value: slices); }
        return replaced;
    }
    // The basis with each member set, the state section through WithStateSection so a compatible compiled catalog
    // carries over, and the directory set.
    private static WorldDefinition Assemble(WorldDefinition basis, Dictionary<string, object?> values, string? documentDirectory) {
        var replacesState = values.Remove(key: StateMemberName, value: out var state);
        Dictionary<string, JsonElement>? extensions = null;

        foreach (var name in values.Keys.Where(predicate: static name => !IsModelMember(name: name)).ToArray()) {
            // A fresh table: the basis's own is shared with every definition built from it.
            extensions ??= ((basis.Extensions is { } held) ? new Dictionary<string, JsonElement>(collection: held, comparer: StringComparer.Ordinal) : new Dictionary<string, JsonElement>(comparer: StringComparer.Ordinal));
            _ = values.Remove(key: name, value: out var value);
            if (value is JsonElement element) { extensions[name] = element; } else { _ = extensions.Remove(key: name); }
        }

        var replaced = WorldDocumentWalker.WithMembers(members: values, root: basis);

        if (extensions is not null) { replaced = (replaced with { Extensions = ((extensions.Count == 0) ? null : extensions) }); }
        if (replacesState) { replaced = replaced.WithStateSection(state: (WorldStateSection?)state); }
        return (string.Equals(a: replaced.DocumentDirectory, b: documentDirectory, comparisonType: StringComparison.Ordinal)
            ? replaced
            : (replaced with { DocumentDirectory = documentDirectory }));
    }
    /// <summary>Reads one root member's value with its declared type.</summary>
    /// <param name="name">The member's JSON name.</param>
    /// <param name="value">The value's JSON bytes.</param>
    /// <param name="context">The reader the value is read through, or <see langword="null"/> for an author's own
    /// bytes.</param>
    /// <returns>The typed value.</returns>
    /// <exception cref="InvalidDataException">No root member has the name, or the value does not read as its type.</exception>
    public static object? Read(string name, ReadOnlySpan<byte> value, WorldJsonContext? context = null) {
        var type = WorldDocumentWalker.MemberType(name: name, owner: typeof(WorldDefinition));

        try {
            if (type is null) {
                return ((DocumentExtensionsPolicy.IsReservedKey(key: name))
                    ? JsonElement.Parse(utf8Json: value)
                    : throw new InvalidDataException(message: $"a {WorldDefinition.SchemaVersion} document has no root member '{name}'"));
            }
            return JsonSerializer.Deserialize(utf8Json: value, jsonTypeInfo: (context ?? WorldJsonContext.Authored).Options.GetTypeInfo(type: type));
        } catch (Exception exception) when (WorldJsonPayload.IsParseFailure(exception: exception)) {
            throw new InvalidDataException(message: $"the document member '{name}' is not valid: {WorldJsonPayload.Reason(exception: exception)}", innerException: exception);
        }
    }
    /// <summary>Writes one root member's typed value as a tree, as the document's serializer writes it.</summary>
    /// <param name="name">The member's JSON name.</param>
    /// <param name="value">The typed value.</param>
    /// <returns>The value's tree, or <see langword="null"/> for a null value.</returns>
    /// <exception cref="InvalidDataException">No root member has the name.</exception>
    public static JsonNode? Write(string name, object? value) {
        if (value is null) { return null; }
        if (value is JsonElement element) { return JsonNode.Parse(utf8Json: System.Runtime.InteropServices.JsonMarshal.GetRawUtf8Value(element: element)); }

        var type = (WorldDocumentWalker.MemberType(name: name, owner: typeof(WorldDefinition))
            ?? throw new InvalidDataException(message: $"a {WorldDefinition.SchemaVersion} document has no root member '{name}'"));

        return JsonSerializer.SerializeToNode(value: value, jsonTypeInfo: WorldJsonContext.Default.Options.GetTypeInfo(type: type));
    }
}
