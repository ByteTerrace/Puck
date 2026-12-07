using Puck.Abstractions;
using Puck.Assets;
using Puck.Hosting.Jobs;
using Puck.Transpiler.Lowering;
using Puck.World.Transpiler.Lowering;
using System.Globalization;
using System.Text;

namespace Puck.World.Transpiler;

public sealed partial class WorldCompileSession {
    // Kept writes can be numerous, and a new compile never waits on them. They use the same file envelope and
    // eviction policy as the whole compile. They drain independently of the queue whole-compilation reads await.
    private static readonly BoundedWorkQueue<Action> KeptWrites = BoundedWorkQueue<Action>.DrainedAtExit(
        concurrency: 1, exitDrain: WritesExitDrain, run: static write => write());
    private static long PendingKeptBytes;
    private const int MaxKeptFileBytes = (64 << 20);

    internal IDocumentKeptPersistence? OpenKept(WorldDocumentVocabulary vocabulary) {
        if ((Directory is not { } directory) || !ReferenceEquals(objA: vocabulary, objB: WorldDocumentVocabulary.Instance)) { return null; }
        var revision = CodeRevision.Current;
        var identity = CompilerIdentity;
        var files = Volatile.Read(location: ref m_state.KeptIndex);
        if ((files is null) || (files.Identity != identity) || (files.Revision != revision) || files.Expired) {
            lock (m_state.PersistLock) {
                files = m_state.KeptIndex;
                if ((files is null) || (files.Identity != identity) || (files.Revision != revision) || files.Expired) {
                    files = new KeptFiles(directory: directory, identity: identity, revision: revision);
                    Volatile.Write(location: ref m_state.KeptIndex, value: files);
                }
            }
        }
        return files;
    }

    // The directory listing indexes candidate names only. Payloads are read at a door miss, under the current
    // compiler identity, and decoded only after the compile cache verifies their envelopes.
    private sealed class KeptFiles(string directory, string identity, int revision) : IDocumentKeptPersistence {
        private readonly long m_listedAt = Environment.TickCount64;
        private readonly string m_prefix = ("kept-" + ContentPin.OfText(text: identity).Hex[..16] + "-");
        private readonly Lazy<ILookup<UInt128, string>> m_paths = new(valueFactory: () => List(directory: directory, identity: identity));

        public string Identity => identity;
        public int Revision => revision;
        public bool Expired => ((Environment.TickCount64 - m_listedAt) >= CacheRetention.EnforceInterval.TotalMilliseconds);

        private static ILookup<UInt128, string> List(string directory, string identity) {
            var prefix = ("kept-" + ContentPin.OfText(text: identity).Hex[..16] + "-");
            var found = new List<(UInt128 Key, string Path, DateTime Used)>();
            try {
                foreach (var entry in new DirectoryInfo(path: directory).EnumerateFiles(searchPattern: (prefix + "*" + EntryExtension))) {
                    var name = entry.Name.AsSpan();
                    if ((name.Length != (prefix.Length + 32 + 1 + ContentPin.HexLength + EntryExtension.Length)) ||
                        !name.StartsWith(value: prefix, comparisonType: StringComparison.Ordinal) ||
                        !name.EndsWith(value: EntryExtension, comparisonType: StringComparison.Ordinal) ||
                        !UInt128.TryParse(s: name.Slice(start: prefix.Length, length: 32), style: NumberStyles.AllowHexSpecifier, provider: CultureInfo.InvariantCulture, result: out var key)) { continue; }
                    found.Add(item: (key, entry.FullName, entry.LastWriteTimeUtc));
                }
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }

            return found.OrderByDescending(keySelector: static item => item.Used)
                .ThenBy(keySelector: static item => item.Path, comparer: StringComparer.Ordinal)
                .ToLookup(keySelector: static item => item.Key, elementSelector: static item => item.Path);
        }

        public IEnumerable<T> Read<T>(UInt128 key, Func<BinaryReader, T> decode) where T : class {
            if (CodeRevision.Current != revision) { yield break; }
            var candidates = m_paths.Value[key];
            string? name = null;
            foreach (var path in candidates) {
                name ??= key.ToString(format: "x32", provider: CultureInfo.InvariantCulture);
                if (ReadPersistedEntry(path: path, identity: identity, key: name, read: decode, maxBytes: MaxKeptFileBytes) is { } record) { yield return record; }
            }
        }

        public void Write(UInt128 key, long weight, Func<BinaryWriter, bool> encode) {
            if ((weight > MaxKeptFileBytes) || (CodeRevision.Current != revision)) { return; }
            if (Interlocked.Add(location1: ref PendingKeptBytes, value: weight) > DocumentKeptEvaluations.DefaultWeightCapacity) {
                _ = Interlocked.Add(location1: ref PendingKeptBytes, value: -weight);
                return;
            }
            KeptWrites.Enqueue(item: () => {
                try {
                    if (CodeRevision.Current != revision) { return; }
                    using var buffer = new MemoryStream();
                    using var writer = new BinaryWriter(output: buffer, encoding: Encoding.UTF8);
                    if (!encode(writer) || (buffer.Length > (MaxKeptFileBytes - 512)) || (CodeRevision.Current != revision)) { return; }
                    var name = key.ToString(format: "x32", provider: CultureInfo.InvariantCulture);
                    var bytes = buffer.GetBuffer().AsMemory(start: 0, length: (int)buffer.Length);
                    // The door groups candidates for proof. The record's content pin gives each distinct candidate
                    // its own file and makes concurrent publications to the same name interchangeable.
                    var variant = ContentPin.Compute(content: bytes.Span).Hex;
                    var path = Path.Combine(path1: directory, path2: (m_prefix + name + "-" + variant + EntryExtension));
                    WritePersistedEntry(path: path, key: name, identity: identity, write: output => output.Write(buffer: bytes.Span));
                } catch (EncoderFallbackException) {
                    // A spelling outside UTF-8 still has its ordinary in-process record.
                } finally {
                    _ = Interlocked.Add(location1: ref PendingKeptBytes, value: -weight);
                }
            });
        }
    }
}
