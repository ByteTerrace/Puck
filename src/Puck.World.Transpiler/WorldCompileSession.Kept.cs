using Puck.Abstractions;
using Puck.Abstractions.Memory;
using Puck.Confinement;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.Transpiler.Lowering;
using Puck.World.Transpiler.Lowering;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Puck.World.Transpiler;

public sealed partial class WorldCompileSession {
    private const int MaxKeptRecordBytes = (64 << 20);
    private const int MaxKeptPackBytes = (512 << 20);
    private const int MaxKeptIdentityPacks = 1024;
    private const int MaxKeptIdentities = 16;
    private const long MaxKeptStoreBytes = (2L << 30);
    private const string KeptExtension = ".kept";
    private static ReadOnlySpan<byte> KeptMagic => "PUCKKEP2"u8;
    private static readonly BoundedWorkQueue<Action> KeptWrites = new(concurrency: 1, run: static write => write());
    private static readonly ConcurrentQueue<KeptPublication> PendingKept = new();
    private static readonly Stopwatch KeptEncoding = new();
    private static long PendingKeptBytes;
    private static long KeptBytesPublished;

    /// <summary>Gets the time the process has spent encoding kept records.</summary>
    public static TimeSpan KeptEncodingTime {
        get { lock (KeptEncoding) { return KeptEncoding.Elapsed; } }
    }

    /// <summary>Opens the compile session's kept records for a world lowering budget.</summary>
    /// <param name="vocabulary">The vocabulary that lowers the source.</param>
    /// <returns>The batch for the shipped vocabulary when the session persists, or null when it is in-memory only.</returns>
    public IDocumentKeptPersistence? OpenKept(WorldDocumentVocabulary vocabulary) {
        if ((Directory is not { } directory) || !ReferenceEquals(objA: vocabulary, objB: WorldDocumentVocabulary.Instance)) { return null; }
        var revision = CodeRevision.Current;
        var identity = CompilerIdentity;
        var index = Volatile.Read(location: ref m_state.KeptIndex);
        if ((index is null) || !index.Current(identity: identity, revision: revision)) {
            lock (m_state.PersistLock) {
                index = m_state.KeptIndex;
                if ((index is null) || !index.Current(identity: identity, revision: revision)) {
                    index = new KeptDirectory(directory: directory, identity: identity, revision: revision);
                    Volatile.Write(location: ref m_state.KeptIndex, value: index);
                }
            }
        }
        return new KeptBatch(directory: index, publishInBackground: Volatile.Read(location: ref m_state.DeferWrites));
    }

    private sealed class KeptDirectory {
        private readonly long m_listedAt = Environment.TickCount64;

        public KeptDirectory(string directory, string identity, int revision) {
            Root = Path.Combine(path1: directory, path2: "evaluations");
            SetPath = Path.Combine(path1: Root, path2: IdentityKeyBuilder.HexOfText(text: identity));
            Identity = identity;
            Revision = revision;
            Packs = new Lazy<KeptPack[]>(valueFactory: List);
        }

        public string Root { get; }
        public string SetPath { get; }
        public string Identity { get; }
        public int Revision { get; }
        public Lazy<KeptPack[]> Packs { get; }

        public bool Current(string identity, int revision) => (Identity == identity) && (Revision == revision) &&
            ((Environment.TickCount64 - m_listedAt) < CacheRetention.EnforceInterval.TotalMilliseconds);

        private KeptPack[] List() {
            try {
                return [.. new DirectoryInfo(path: SetPath).EnumerateFiles(searchPattern: ("*" + KeptExtension))
                    .OrderByDescending(keySelector: static file => file.LastWriteTimeUtc)
                    .ThenBy(keySelector: static file => file.Name, comparer: StringComparer.Ordinal)
                    .Select(selector: file => new KeptPack(path: file.FullName, identity: Identity))];
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                return [];
            }
        }
    }

    // The compiler owns this batch until Complete gives its offers to the writer. A read borrows one pack handle and
    // one record buffer until the compile ends. Eviction can unlink a pack with those reads in progress.
    private sealed class KeptBatch(KeptDirectory directory, bool publishInBackground) : IDocumentKeptPersistence {
        static KeptBatch() {
            // These types own the world compiler's annotation facts. A proof can decode one before the first
            // evaluation visits the member that reads it.
            RuntimeHelpers.RunClassConstructor(type: typeof(DocumentLowering).TypeHandle);
            RuntimeHelpers.RunClassConstructor(type: typeof(WorldDocumentEmitter).TypeHandle);
        }

        private List<KeptOffer>? m_offers;
        private long m_weight;
        private FileStream? m_file;
        private KeptPack? m_open;
        private OwnedBuffer<byte>? m_bytes;

        private bool Current => (CodeRevision.Current == directory.Revision);
        public bool HasCandidates => Current && (directory.Packs.Value.Length > 0);

        public IEnumerable<(T Record, Action Used)>? Read<T, TState>(UInt128 key, TState state, Func<Stream, TState, T> decode) where T : class {
            if (!Current) { return null; }
            var packs = directory.Packs.Value;
            for (var pack = 0; pack < packs.Length; pack++) {
                var records = packs[pack].Records.Value;
                var row = FindKept(records: records, key: key);
                if ((row < records.Length) && (records[row].Key == key)) {
                    return ReadFrom(packs: packs, firstPack: pack, firstRow: row, key: key, state: state, decode: decode);
                }
            }
            return null;
        }

        private IEnumerable<(T Record, Action Used)> ReadFrom<T, TState>(KeptPack[] packs, int firstPack, int firstRow, UInt128 key, TState state, Func<Stream, TState, T> decode) where T : class {
            List<UInt128>? seen = null;
            for (var at = firstPack; at < packs.Length; at++) {
                var pack = packs[at];
                var records = pack.Records.Value;
                var start = (at == firstPack ? firstRow : FindKept(records: records, key: key));
                for (var row = start; (row < records.Length) && (records[row].Key == key); row++) {
                    var entry = records[row];
                    if (seen?.Contains(item: entry.Digest) is true) { continue; }
                    if (ReadRecord(pack: pack, entry: entry, state: state, decode: decode) is { } record) {
                        (seen ??= new(capacity: 4)).Add(item: entry.Digest);
                        yield return (record, pack.Used);
                    }
                }
            }
        }

        private unsafe T? ReadRecord<T, TState>(KeptPack pack, KeptEntry entry, TState state, Func<Stream, TState, T> decode) where T : class {
            try {
                if (!ReferenceEquals(objA: m_open, objB: pack)) {
                    m_file?.Dispose();
                    m_open = null;
                    m_file = OpenPack(path: pack.Path);
                    m_open = pack;
                }
                var file = m_file!;
                if ((entry.Length > (file.Length - entry.Offset)) || !Current) { return null; }
                var buffer = (m_bytes ??= new OwnedBuffer<byte>(allocator: null));
                buffer.Resize(length: entry.Length, clear: false);
                var bytes = buffer.GetSpan();
                file.Position = entry.Offset;
                file.ReadExactly(buffer: bytes);
                if (IdentityKeyBuilder.Of(content: bytes) != entry.Digest) { return null; }

                fixed (byte* start = bytes) {
                    using var stream = new UnmanagedMemoryStream(pointer: start, length: bytes.Length);
                    var value = decode(stream, state);
                    if (stream.Position != stream.Length) { return null; }
                    return value;
                }
            } catch (Exception exception) when (InvalidCacheRead(exception: exception)) {
                return null;
            }
        }

        public void Write(UInt128 key, long weight, Func<Stream, bool> encode) {
            if ((weight > MaxKeptRecordBytes) || !Current) { return; }
            if (Interlocked.Add(location1: ref PendingKeptBytes, value: weight) > DocumentKeptEvaluations.DefaultWeightCapacity) {
                _ = Interlocked.Add(location1: ref PendingKeptBytes, value: -weight);
                return;
            }
            m_weight += weight;
            (m_offers ??= []).Add(item: new KeptOffer(Key: key, Encode: encode));
        }

        public void Complete() {
            if ((m_offers is not { } offers) || !Current) { return; }
            var publication = new KeptPublication(directory: directory, offers: offers, weight: m_weight);
            if (publishInBackground) {
                KeptWrites.Enqueue(item: () => publication.Publish());
            } else {
                PendingKept.Enqueue(item: publication);
            }
            m_offers = null;
            m_weight = 0;
        }

        public void Dispose() {
            m_file?.Dispose();
            (m_bytes as IDisposable)?.Dispose();
            m_offers = null;
            _ = Interlocked.Add(location1: ref PendingKeptBytes, value: -m_weight);
            m_weight = 0;
        }
    }

    private readonly record struct KeptOffer(UInt128 Key, Func<Stream, bool> Encode);

    /// <summary>Offers the process's pending kept evaluations for publication after its compile work is complete.
    /// Waits up to <paramref name="timeout"/>. This is optional since an unpublished evaluation can be derived again.</summary>
    /// <param name="timeout">The time available to publish.</param>
    /// <returns>Whether the writer and pending queue are empty.</returns>
    public static bool PublishKeptEvaluations(TimeSpan timeout) =>
        PublishKeptEvaluations(clock: Stopwatch.StartNew(), until: timeout, encodeUntil: timeout);

    private static bool PublishKeptEvaluations(Stopwatch clock, TimeSpan until, TimeSpan encodeUntil) {
        if (!PendingKept.IsEmpty && (clock.Elapsed < encodeUntil)) {
            KeptWrites.Enqueue(item: () => {
                bool CanEncode() => (clock.Elapsed < encodeUntil);
                while (CanEncode() && PendingKept.TryDequeue(result: out var publication)) {
                    publication.Publish(canEncode: CanEncode);
                }
            });
        }
        return KeptWrites.WaitIdle(timeout: (until - clock.Elapsed)) && PendingKept.IsEmpty;
    }

    private sealed class KeptPublication(KeptDirectory directory, List<KeptOffer> offers, long weight) {
        private bool Current => (CodeRevision.Current == directory.Revision);
        public void Publish(Func<bool>? canEncode = null) {
            try {
                if (!Current) { return; }
                var path = Path.Combine(path1: directory.SetPath, path2: (Guid.NewGuid().ToString(format: "N") + KeptExtension));
                using (var hold = CacheRetention.HoldSet(setDirectory: directory.SetPath)) {
                    if (hold is null) { return; }
                    long bytes = 0;
                    AtomicFile.WriteVerifiedCache(path: path, state: (Publication: this, canEncode), write: (stream, state) => {
                        state.Publication.WritePack(output: stream, canEncode: state.canEncode);
                        bytes = stream.Position;
                    });
                    _ = Interlocked.Add(location1: ref KeptBytesPublished, value: bytes);
                    _ = CacheRetention.EnforceOnWrite(directory: directory.SetPath, bound: CacheBound.Entries(maxEntries: MaxKeptIdentityPacks),
                        isEntry: IsKeptEntry, inUse: path);
                }
                _ = CacheRetention.EnforceSetsOnWrite(directory: directory.Root, bound: new CacheBound(MaxEntries: MaxKeptIdentities, MaxBytes: MaxKeptStoreBytes),
                    isEntry: IsKeptEntry, inUse: path);
            } catch (Exception exception) when (CanDiscardKeptWrite(exception: exception)) {
                // Refused or empty publications have no entry to retain.
            } finally {
                _ = Interlocked.Add(location1: ref PendingKeptBytes, value: -weight);
            }
        }

        private void WritePack(Stream output, Func<bool>? canEncode) {
            var index = new List<KeptEntry>(capacity: offers.Count);
            var seen = new HashSet<(UInt128 Key, UInt128 Digest)>();
            using var record = new RentedMemoryStream(maximumLength: MaxKeptRecordBytes);
            foreach (var (key, encode) in offers) {
                if (canEncode?.Invoke() is false) { break; }
                record.Clear();
                if (!EncodeKept(encode: encode, stream: record)) { continue; }
                if ((output.Position + record.Length) > (MaxKeptPackBytes - (offers.Count * (long)KeptEntry.Size) - 1024)) { break; }
                var bytes = record.Written;
                var digest = IdentityKeyBuilder.Of(content: bytes);
                if (!seen.Add(item: (key, digest))) { continue; }
                index.Add(item: new KeptEntry(Key: key, Digest: digest, Offset: (int)output.Position, Length: bytes.Length));
                output.Write(buffer: bytes);
            }
            if ((index.Count == 0) || !Current) { throw new EmptyKeptPack(); }

            index.Sort(comparison: static (left, right) => (left.Key == right.Key)
                ? right.Offset.CompareTo(value: left.Offset) : left.Key.CompareTo(value: right.Key));
            record.Clear();
            using var writer = new BinaryWriter(output: record, encoding: Encoding.UTF8, leaveOpen: true);
            writer.Write(buffer: KeptMagic);
            writer.Write(value: directory.Identity);
            writer.Write(value: index.Count);
            foreach (var entry in index) { entry.Write(writer: writer); }
            var manifest = record.Written;
            output.Write(buffer: manifest);
            Span<byte> footer = stackalloc byte[IdentityKeyBuilder.SizeInBytes + sizeof(int)];
            IdentityKeyBuilder.KeyTo(content: manifest, destination: footer);
            BinaryPrimitives.WriteInt32LittleEndian(destination: footer[IdentityKeyBuilder.SizeInBytes..], value: manifest.Length);
            output.Write(buffer: footer);
        }

    }

    private sealed class EmptyKeptPack : Exception;

    private static bool EncodeKept(Func<Stream, bool> encode, Stream stream) {
        lock (KeptEncoding) { KeptEncoding.Start(); }
        try {
            return encode(stream);
        } catch (Exception exception) when (CanDiscardKeptWrite(exception: exception)) {
            return false;
        } finally {
            lock (KeptEncoding) { KeptEncoding.Stop(); }
        }
    }

    private static bool CanDiscardKeptWrite(Exception exception) =>
        exception is not (OutOfMemoryException or StackOverflowException or AccessViolationException);

    private static bool IsKeptEntry(string name) => name.EndsWith(value: KeptExtension, comparisonType: StringComparison.Ordinal);

    private readonly record struct KeptEntry(UInt128 Key, UInt128 Digest, int Offset, int Length) {
        public const int Size = ((2 * IdentityKeyBuilder.SizeInBytes) + (2 * sizeof(int)));

        public void Write(BinaryWriter writer) {
            Span<byte> row = stackalloc byte[Size];
            BinaryPrimitives.WriteUInt128LittleEndian(destination: row, value: Key);
            BinaryPrimitives.WriteUInt128LittleEndian(destination: row[16..], value: Digest);
            BinaryPrimitives.WriteInt32LittleEndian(destination: row[32..], value: Offset);
            BinaryPrimitives.WriteInt32LittleEndian(destination: row[36..], value: Length);
            writer.Write(buffer: row);
        }

        public static KeptEntry Read(ReadOnlySpan<byte> row) => new(
            Key: BinaryPrimitives.ReadUInt128LittleEndian(source: row),
            Digest: BinaryPrimitives.ReadUInt128LittleEndian(source: row[16..]),
            Offset: BinaryPrimitives.ReadInt32LittleEndian(source: row[32..]),
            Length: BinaryPrimitives.ReadInt32LittleEndian(source: row[36..]));
    }

    private sealed class PackUse(string path) {
        private int m_stamped;

        public void Stamp() {
            if ((Volatile.Read(location: ref m_stamped) == 0) && (Interlocked.Exchange(location1: ref m_stamped, value: 1) == 0)) {
                CacheRetention.Stamp(path: path);
            }
        }
    }

    private sealed class KeptPack(string path, string identity) {
        public string Path { get; } = path;
        public Lazy<KeptEntry[]> Records { get; } = new(valueFactory: () => ReadIndex(path: path, identity: identity));
        public Action Used { get; } = new PackUse(path: path).Stamp;
    }

    // The footer locates a checksummed manifest. It binds offsets and payload digests to the full compiler identity
    // and the respective door keys. A reader can verify a selected record without bringing the rest into memory.
    private static KeptEntry[] ReadIndex(string path, string identity) {
        try {
            using var file = OpenPack(path: path);
            Span<byte> footer = stackalloc byte[IdentityKeyBuilder.SizeInBytes + sizeof(int)];
            if ((file.Length < footer.Length) || (file.Length > MaxKeptPackBytes)) { return []; }
            file.Position = (file.Length - footer.Length);
            file.ReadExactly(buffer: footer);
            var length = BinaryPrimitives.ReadInt32LittleEndian(source: footer[IdentityKeyBuilder.SizeInBytes..]);
            var start = (file.Length - footer.Length - length);
            if ((start < 0) || (length < (KeptMagic.Length + sizeof(int)))) { return []; }
            using var lease = RentedArrays.Rent(minimumLength: length, array: out byte[] bytes);
            file.Position = start;
            file.ReadExactly(buffer: bytes.AsSpan(start: 0, length: length));
            var manifest = bytes.AsSpan(start: 0, length: length);
            if (!manifest.StartsWith(value: KeptMagic) ||
                (IdentityKeyBuilder.Of(content: manifest) != BinaryPrimitives.ReadUInt128BigEndian(source: footer))) { return []; }
            using var stream = new MemoryStream(bytes, KeptMagic.Length, (length - KeptMagic.Length), writable: false);
            using var reader = new BinaryReader(input: stream, encoding: Encoding.UTF8);
            if (reader.ReadString() != identity) { return []; }
            var count = reader.ReadInt32();
            if ((count <= 0) || ((count * (long)KeptEntry.Size) != (stream.Length - stream.Position))) { return []; }
            var records = new KeptEntry[count];
            var rows = manifest[(KeptMagic.Length + (int)stream.Position)..];
            for (var index = 0; index < count; index++) {
                var entry = KeptEntry.Read(row: rows[(index * KeptEntry.Size)..]);
                if ((entry.Offset < 0) || (entry.Length <= 0) || (entry.Length > MaxKeptRecordBytes) ||
                    (entry.Length > (start - entry.Offset)) || ((index > 0) && (records[index - 1].Key > entry.Key))) { return []; }
                records[index] = entry;
            }
            return records;
        } catch (Exception exception) when (InvalidCacheRead(exception: exception)) {
            return [];
        }
    }

    private static FileStream OpenPack(string path) => new(
        path: path, mode: FileMode.Open, access: FileAccess.Read, share: (FileShare.Read | FileShare.Delete), bufferSize: 4096);

    private static int FindKept(KeptEntry[] records, UInt128 key) => PartitionPoint.Of<KeptEntry, UInt128>(
        span: records, state: key, isBefore: static (key, entry) => (entry.Key < key));
}
