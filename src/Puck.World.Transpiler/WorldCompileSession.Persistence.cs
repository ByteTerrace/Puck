using System.Diagnostics;
using Puck.Confinement;
using System.Text;
using Puck.Assets;
using Puck.Maths;
using Puck.Hosting.Jobs;

namespace Puck.World.Transpiler;

public sealed partial class WorldCompileSession {
    // Reads an entry back when it is whole and is this identity's entry for this key. `stands`, when given, reads the
    // input facts the entry begins with and answers whether they still hold; it is asked before the entry is read whole
    // or its digest checked, so an entry whose inputs moved costs the read of its facts, never of its body. A fact read
    // from a damaged entry can only fail to hold, and a damaged entry whose facts happen to hold fails its digest after.
    private T? ReadPersisted<T>(string key, Func<BinaryReader, T> read, string? identity = null, Func<BinaryReader, bool>? stands = null) where T : class {
        identity ??= CompilerIdentity;
        return (EntryPath(identity: identity, key: key) is { } path && File.Exists(path: path)
            ? ReadPersistedEntry(path: path, identity: identity, key: key, read: read, stands: stands)
            : null);
    }

    private static T? ReadPersistedEntry<T>(string path, string identity, string key, Func<BinaryReader, T> read, Func<BinaryReader, bool>? stands = null) where T : class {
        try {
            T value;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) {
                var size = file.Length;
                if (size > MaxPersistedBytes || size > Array.MaxLength || size < Magic.Length + IdentityKeyBuilder.SizeInBytes) { return null; }
                Span<byte> magic = stackalloc byte[Magic.Length];
                file.ReadExactly(magic);
                if (!magic.SequenceEqual(Magic)) { return null; }
                if (stands is not null) {
                    using var prefix = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
                    if (prefix.ReadString() != identity || prefix.ReadString() != key || !stands(prefix)) { return null; }
                }

                // Entries are atomically replaced. Verify the complete body before decoding any
                // product and rewind the same open file, even if a newer entry now has its name.
                var end = size - IdentityKeyBuilder.SizeInBytes;
                file.Position = Magic.Length;
                var hash = new IdentityKeyBuilder();
                hash.Append(magic);
                Span<byte> block = stackalloc byte[16384];
                while (file.Position < end) {
                    var part = block[..(int)Math.Min(block.Length, end - file.Position)];
                    file.ReadExactly(part);
                    hash.Append(part);
                }
                Span<byte> digest = stackalloc byte[IdentityKeyBuilder.SizeInBytes];
                hash.KeyTo(digest);
                var expected = block[..digest.Length];
                file.ReadExactly(expected);
                if (!digest.SequenceEqual(expected)) { return null; }
                file.Position = Magic.Length;
                using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);

                if ((reader.ReadString() != identity) || (reader.ReadString() != key)) { return null; }
                value = read(reader);

                if (file.Position != end) { return null; }
            }
            // A served entry is used now, so the directory's retention keeps it over entries no read wants.
            Puck.Abstractions.CacheRetention.Stamp(path: path);
            return value;
        } catch (Exception exception) when (InvalidCacheRead(exception: exception)) {
            return null;
        }
    }

    private static bool InvalidCacheRead(Exception exception) =>
        exception is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or ArgumentException or OverflowException or System.Text.Json.JsonException;
    // Hash while writing the atomic file, without an entry-sized staging buffer.
    private void WritePersisted(string key, Action<BinaryWriter> write, string identity) {
        if (EntryPath(identity: identity, key: key) is not { } path) { return; }
        WritePersistedEntry(path: path, key: key, write: write, identity: identity);
    }

    private static void WritePersistedEntry(string path, string key, Action<BinaryWriter> write, string identity) {
        try {
            AtomicFile.WriteVerifiedCache(path: path, state: (key, write, identity), write: static (stream, entry) => {
                using var hashing = new Puck.Abstractions.IdentityKeyStream(inner: stream);

                using (var writer = new BinaryWriter(hashing, Encoding.UTF8, leaveOpen: true)) {
                    writer.Write(buffer: Magic);
                    writer.Write(value: entry.identity);
                    writer.Write(value: entry.key);
                    entry.write(writer);
                }
                stream.Write(buffer: hashing.Key());
            });
            // The bound holds the most recently used entries, the one just written among them, and listing the
            // directory also removes the temporaries a killed write abandoned.
            _ = Puck.Abstractions.CacheRetention.EnforceOnWrite(
                bound: new Puck.Abstractions.CacheBound(MaxBytes: MaxPersistedBytes, MaxEntries: MaxPersistedEntries),
                directory: Path.GetDirectoryName(path: path)!,
                inUse: path,
                isEntry: static name => name.EndsWith(comparisonType: StringComparison.Ordinal, value: EntryExtension)
            );
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            // A refused write only costs a future derivation.
        }
    }

    // A deferring session's compiles, composed images and layers (DeferWrites) are written here, off the thread that made
    // them, one at a time in the order they came: a reload's compile and recomposition hold what they made in memory at
    // once (Held, WorldDefinitionFileSource) and never wait for the disk. A read of a compile or a composition waits for
    // the writes queued before it. At exit these whole products get a bounded drain of their own.
    private static readonly TimeSpan WriteReadWait = TimeSpan.FromSeconds(seconds: 10);
    private static readonly TimeSpan ExitWriteBudget = TimeSpan.FromMilliseconds(milliseconds: 50);
    private static readonly BoundedWorkQueue<Action> Writes = new(concurrency: 1, run: static write => write());

    /// <summary>Reports the process exit drain duration, the process's kept publication time and its published
    /// kept bytes, in that order.</summary>
    public static event Action<TimeSpan, TimeSpan, long>? ExitWritesMeasured;

    static WorldCompileSession() => AppDomain.CurrentDomain.ProcessExit += static (_, _) => DrainExitWrites();

    private static void DrainExitWrites() {
        var clock = Stopwatch.StartNew();
        _ = Writes.WaitIdle(timeout: ExitWriteBudget);
        DrainKeptWrites();
        clock.Stop();
        var (elapsed, bytes) = KeptPublicationWork;
        ExitWritesMeasured?.Invoke(clock.Elapsed, elapsed, bytes);
    }

    private static void WaitForWrites() {
        if (Writes.Unfinished > 0) { _ = Writes.WaitIdle(timeout: WriteReadWait); }
    }
    /// <inheritdoc />
    public WorldComposedDocument? ReadComposition(string key) {
        WaitForWrites();
        return ReadPersisted(key: ("composition\0" + key), read: ReadImage);
    }

    // The layer key already carries the reached code and input digests. Use the same envelope and retention
    // as the compile cache without adding the assembly identity of its transport to the layer's name.
    private const string CompositionLayerIdentity = "composition-layer";
    T? IWorldCompositionStore.ReadLayer<T>(string key, Func<BinaryReader, T> read) where T : class =>
        ReadPersisted(identity: CompositionLayerIdentity, key: key, read: read);

    void IWorldCompositionStore.WriteLayer(string key, Action<BinaryWriter> write) =>
        ScheduleWrite(identity: CompositionLayerIdentity, key: key, write: write);
    private static WorldComposedDocument ReadImage(BinaryReader reader) {
        var inputs = ReadInputs(reader: reader);
        var reach = reader.ReadInt32();
        var json = ReadBytes(reader: reader);
        var links = new WorldComposedLink[BinaryCacheEntry.ReadCount(reader: reader)];

        for (var index = 0; (index < links.Length); index++) {
            var path = reader.ReadString();
            var digest = reader.ReadBytes(count: 32);

            links[index] = new WorldComposedLink(bytes: (reader.ReadBoolean() ? ReadBytes(reader: reader) : null), digest: digest, path: path);
        }
        if ((links.Length > 0) && (links[0].Bytes is null)) { throw new InvalidDataException(message: "A composition's own document has no bytes."); }
        if ((links.Length == 0) || (reach < 0) || (reach >= WorldDocumentBasis.MaxChainDepth)) { throw new InvalidDataException(message: "Invalid composition reach or chain."); }
        return new WorldComposedDocument(Chain: links, ComposedJson: json, Inputs: inputs, Reach: reach).ReadLayerIndex(reader: reader);
    }
    /// <inheritdoc />
    /// <remarks>A session that defers its writes (<see cref="DeferWrites"/>) queues the image and writes it off the
    /// calling thread; <see cref="ReadComposition"/> waits for it.</remarks>
    public void WriteComposition(string key, WorldComposedDocument image) {
        ArgumentNullException.ThrowIfNull(argument: image);

        var inputs = (image.Inputs ?? throw new ArgumentException(message: "A persistent composition requires its input facts.", paramName: nameof(image)));
        ScheduleWrite(key: ("composition\0" + key), write: writer => WriteImage(image: image, inputs: inputs, writer: writer));
    }

    // Writes an entry now, or queues the write for a deferring session. The entry is named under the identity of the
    // code that made it, read here before queueing, so a code update applied meanwhile never files a product under the
    // newer code.
    private void ScheduleWrite(string key, Action<BinaryWriter> write, string? identity = null) {
        identity ??= CompilerIdentity;
        if (Volatile.Read(location: ref m_state.DeferWrites)) {
            Writes.Enqueue(item: () => WritePersisted(identity: identity, key: key, write: write));
        } else {
            WritePersisted(identity: identity, key: key, write: write);
        }
    }
    private static void WriteImage(WorldComposedDocument image, IReadOnlyList<CompileInput> inputs, BinaryWriter writer) {
        WriteInputs(writer: writer, inputs: inputs);
        writer.Write(value: image.Reach);
        writer.Write(value: image.ComposedJson.Length);
        writer.Write(buffer: image.ComposedJson);
        // Every link is kept by its digest, which the content pin folds; only the image's own document keeps its
        // bytes, which a reader compares with its own (the input facts prove every other read).
        writer.Write(value: image.Chain.Count);
        for (var index = 0; (index < image.Chain.Count); index++) {
            var link = image.Chain[index];

            writer.Write(value: link.Path);
            writer.Write(buffer: link.Digest);
            writer.Write(value: (index == 0));
            if (index == 0) {
                writer.Write(value: link.Bytes!.Length);
                writer.Write(buffer: link.Bytes);
            }
        }
        image.WriteLayerIndex(writer: writer);
    }

    private static byte[] ReadBytes(BinaryReader reader) => reader.ReadBytes(count: BinaryCacheEntry.ReadCount(reader: reader));
}
