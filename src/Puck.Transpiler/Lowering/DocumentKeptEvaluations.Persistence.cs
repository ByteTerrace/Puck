using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Units;
using System.Text;
using static Puck.Assets.BinaryCacheEntry;
using static Puck.Transpiler.Lowering.DocumentCatalogDigests;

namespace Puck.Transpiler.Lowering;

/// <summary>Transports kept evaluations through the host's compile cache for one code identity.</summary>
public interface IDocumentKeptPersistence : IDisposable {
    /// <summary>Gets whether the store has published records to look up.</summary>
    bool HasCandidates { get; }
    /// <summary>Reads candidates through the supplied decoder and returns a callback to mark each candidate used
    /// after it proves its reads.</summary>
    IEnumerable<(T Record, Action Used)>? Read<T, TState>(UInt128 key, TState state, Func<Stream, TState, T> decode) where T : class;
    /// <summary>Offers a record for publication. An encoder that returns false leaves no entry.</summary>
    void Write(UInt128 key, long weight, Func<Stream, bool> encode);
    /// <summary>Offers the finished compilation's records for atomic publication.</summary>
    void Complete();
}

/// <summary>Spells the positions and facts supplied by a particular vocabulary.</summary>
public interface IDocumentKeptVocabulary {
    /// <summary>Returns a stable name for a position, or null if the position has no persistent spelling.</summary>
    string? PositionKey(object? position);
    /// <summary>Writes a positioned binding read, returning false if it has no persistent spelling.</summary>
    bool WritePosition(BinaryWriter writer, object position);
    /// <summary>Reads a positioned binding read.</summary>
    object ReadPosition(BinaryReader reader);
    /// <summary>Writes a vocabulary fact, returning false if it has no persistent spelling.</summary>
    bool WriteFact(BinaryWriter writer, IDocumentFact fact);
    /// <summary>Reads a vocabulary fact.</summary>
    IDocumentFact ReadFact(BinaryReader reader);
    /// <summary>Gets the codec for a named vocabulary catalog, or refuses an unknown name.</summary>
    DocumentCatalogEncoding CatalogEncoding(string name);
}

public sealed partial class DocumentKeptEvaluations {
    // A child is reopened through the current vocabulary with the exact syntax node from the current declaration.
    // Its stored index names an immediate or nested child of that declaration, never a closure from the old compile.
    private sealed class ChildSites {
        private static readonly Puck.Abstractions.CodeDerivedTable<SyntaxNode, ChildSites> Held = new();
        private readonly List<CallExpressionNode> m_calls = [];
        private readonly Dictionary<CallExpressionNode, int> m_indices = new(comparer: ReferenceEqualityComparer.Instance);

        private ChildSites(SyntaxNode declaration) => Visit(node: declaration);
        public static ChildSites Of(SyntaxNode declaration) => Held.GetValue(key: declaration, derive: static node => new ChildSites(node));
        public int Index(CallExpressionNode call) => m_indices.GetValueOrDefault(key: call, defaultValue: -1);
        public CallExpressionNode At(int index) => (((uint)index < (uint)m_calls.Count)
            ? m_calls[index] : throw new InvalidDataException(message: "Unknown kept child invocation."));

        private void Visit(SyntaxNode node) {
            if ((node is CallExpressionNode call) && m_indices.TryAdd(key: call, value: m_calls.Count)) { m_calls.Add(item: call); }
            foreach (var child in node.Children()) { Visit(node: child); }
        }
    }

    private readonly record struct DiskKey(IDocumentKeptPersistence Store, IDocumentKeptVocabulary Vocabulary, UInt128 Digest);

    private static DiskKey? OnDisk(Key key, DocumentEvaluationBudget budget) {
        if ((budget.KeptPersistence is not { } store) || (key.Vocabulary is not IDocumentKeptVocabulary vocabulary) ||
            (vocabulary.PositionKey(position: key.Position) is not { } position)) { return null; }
        var hash = Fresh(held: ref KeyHasher);

        AppendDigest(hash: hash, digest: key.Digest);
        AppendText(hash: hash, text: position);
        return new DiskKey(Store: store, Vocabulary: vocabulary, Digest: hash.GetCurrentHashAsUInt128());
    }

    private static Kept[]? ReadRecords(DiskKey disk, SyntaxNode declaration, ReplayExpansion? replay) {
        using var records = disk.Store.Read(key: disk.Digest, state: (disk.Vocabulary, Declaration: declaration, Replay: replay), decode: static (stream, state) =>
            ReadRecord(stream: stream, vocabulary: state.Vocabulary, declaration: state.Declaration, replay: state.Replay))?.GetEnumerator();
        if ((records is null) || !records.MoveNext()) { return null; }
        var first = FromDisk(candidate: records.Current);
        if (!records.MoveNext()) { return [first]; }
        var variants = new List<Kept>(capacity: MostVariants) { first, FromDisk(candidate: records.Current) };
        while ((variants.Count < MostVariants) && records.MoveNext()) { variants.Add(item: FromDisk(candidate: records.Current)); }
        return [.. variants];

        static Kept FromDisk((Kept Record, Action Used) candidate) {
            candidate.Record.DiskUse = candidate.Used;
            return candidate.Record;
        }
    }

    private enum FactKind : byte { Catalog, AbsentCatalog, Input, Annotation, Vocabulary }

    private static void Publish(DiskKey disk, SyntaxNode declaration, Kept record) =>
        disk.Store.Write(key: disk.Digest, weight: record.Weight, encode: stream =>
            WriteRecord(stream: stream, kept: record, vocabulary: disk.Vocabulary, declaration: declaration));

    private static bool WriteRecord(Stream stream, Kept kept, IDocumentKeptVocabulary vocabulary, SyntaxNode declaration) {
        using var writer = new RecordWriter(stream: stream);
        writer.Write(value: kept.Reads.Length);
        foreach (var read in kept.Reads) {
            if (!WriteRead(writer: writer, read: read, vocabulary: vocabulary, declaration: declaration)) { return false; }
        }

        writer.Write(value: kept.Work);
        writer.Write(value: kept.Weight);
        WriteDepth(writer: writer, depth: kept.Height);
        WriteDigest(writer: writer, digest: kept.ResultDigest);
        writer.Write(value: kept.Expanded.Length);
        foreach (var digest in kept.Expanded) { WriteDigest(writer: writer, digest: digest); }
        kept.Value.Write(writer: writer);
        writer.Write(value: kept.Entries.Length);
        foreach (var (pointer, origin) in kept.Entries) {
            writer.Write(value: pointer);
            origin.Write(writer: writer);
        }
        return true;
    }

    private static Kept ReadRecord(Stream stream, IDocumentKeptVocabulary vocabulary, SyntaxNode declaration, ReplayExpansion? replay) {
        using var reader = new RecordReader(stream: stream);
        var reads = new Read[ReadCount(reader: reader)];
        for (var index = 0; index < reads.Length; index++) { reads[index] = ReadRead(reader: reader, vocabulary: vocabulary, declaration: declaration, replay: replay); }
        var work = reader.ReadInt32();
        var weight = reader.ReadInt64();
        var height = ReadDepth(reader: reader);
        var result = ReadDigest(reader: reader);
        var expanded = new UInt128[ReadCount(reader: reader)];
        for (var index = 0; index < expanded.Length; index++) { expanded[index] = ReadDigest(reader: reader); }
        var value = KeptValue.Read(reader: reader);
        var entries = new KeyValuePair<string, SourceOrigin>[ReadCount(reader: reader)];
        for (var index = 0; index < entries.Length; index++) { entries[index] = new(reader.ReadString(), SourceOrigin.Read(reader: reader)); }
        return new Kept(reads: reads, expanded: expanded, work: work, height: height, value: value, entries: entries,
            weight: weight, argumentTrial: 0) { ResultDigest = result };
    }

    // A root overlay repeats the same source paths, field names and scalar texts across thousands of entries.
    // Encode each text once per record and share the decoded string at every reference to it.
    private static readonly Encoding RecordText = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    [ThreadStatic]
    private static Dictionary<string, int>? WriteTexts;
    [ThreadStatic]
    private static List<string>? RecordReadTexts;

    private sealed class RecordWriter : BinaryWriter {
        private readonly Dictionary<string, int> m_texts;

        public RecordWriter(Stream stream) : base(output: stream, encoding: RecordText, leaveOpen: true) {
            m_texts = (WriteTexts ?? new(comparer: StringComparer.Ordinal));
            WriteTexts = null;
        }

        public override void Write(string value) {
            if (m_texts.TryGetValue(key: value, value: out var index)) {
                Write7BitEncodedInt(value: index);
                return;
            }
            m_texts.Add(key: value, value: (m_texts.Count + 1));
            Write7BitEncodedInt(value: 0);
            base.Write(value: value);
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                m_texts.Clear();
                WriteTexts = m_texts;
            }
            base.Dispose(disposing: disposing);
        }
    }

    private sealed class RecordReader : BinaryReader {
        private readonly List<string> m_texts;

        public RecordReader(Stream stream) : base(input: stream, encoding: RecordText, leaveOpen: true) {
            m_texts = (RecordReadTexts ?? []);
            RecordReadTexts = null;
        }

        public override string ReadString() {
            var index = Read7BitEncodedInt();
            if (index == 0) {
                var text = ReadNewString();
                m_texts.Add(item: text);
                return text;
            }
            if ((uint)(index - 1) >= (uint)m_texts.Count) { throw new InvalidDataException(message: "Unknown kept text index."); }
            return m_texts[index - 1];
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                m_texts.Clear();
                RecordReadTexts = m_texts;
            }
            base.Dispose(disposing: disposing);
        }

        // The verified record is already contiguous. Decode directly from it, including long program texts that
        // BinaryReader would otherwise assemble in a StringBuilder.
        private unsafe string ReadNewString() {
            if (BaseStream is not UnmanagedMemoryStream record) { return base.ReadString(); }
            var count = Read7BitEncodedInt();
            if ((count < 0) || (count > (record.Length - record.Position))) {
                throw new InvalidDataException(message: "Invalid kept text length.");
            }
            if (count == 0) { return string.Empty; }
            var text = RecordText.GetString(bytes: new ReadOnlySpan<byte>(pointer: record.PositionPointer, length: count));
            record.Position += count;
            return text;
        }
    }

    private static bool WriteRead(BinaryWriter writer, Read read, IDocumentKeptVocabulary vocabulary, SyntaxNode declaration) {
        writer.Write(value: (byte)read.Kind);
        writer.Write(value: read.Name);
        WriteOptionalText(writer: writer, text: read.Field);
        writer.Write(value: read.State.Evaluating);
        WriteOptionalText(writer: writer, text: read.State.Field);
        WriteUnit(writer: writer, unit: read.State.Destination);
        WriteUnit(writer: writer, unit: read.State.Active);
        WriteDigest(writer: writer, digest: (read.Kind == ReadKind.Write ? ((DocumentCatalog.IWrite)read.Position!).ValueDigest() : read.Digest));
        WriteDepth(writer: writer, depth: read.Offset);
        switch (read.Kind) {
            case ReadKind.ValueAt or ReadKind.ArgumentAt:
                return vocabulary.WritePosition(writer: writer, position: read.Position!);
            case ReadKind.Value or ReadKind.Argument:
                var steps = (read.Position as MemberPath)?.Steps ?? [];
                writer.Write(value: steps.Length);
                foreach (var step in steps) {
                    WriteOptionalText(writer: writer, text: step.Name);
                    writer.Write(value: step.Index);
                }
                break;
            case ReadKind.Dimension or ReadKind.ArgumentDimension:
                var dimension = (InferredDimension)read.Position!;
                writer.Write(value: (byte)dimension.Knowledge);
                WriteDimension(writer: writer, dimension: dimension.Dimension);
                break;
            case ReadKind.Fact:
                var fact = (IDocumentFact)read.Position!;
                switch (fact) {
                    case DocumentCatalog.CatalogFact catalog:
                        writer.Write(value: (byte)FactKind.Catalog);
                        catalog.Write(writer: writer);
                        break;
                    case DocumentCatalog.AbsentAnnotation annotation:
                        writer.Write(value: (byte)FactKind.AbsentCatalog);
                        writer.Write(value: annotation.Name);
                        break;
                    case InputFact input:
                        writer.Write(value: (byte)FactKind.Input);
                        WriteInput(writer: writer, input: input.Question);
                        break;
                    case var _ when DocumentAnnotation.Asked(fact: fact) is { } key:
                        writer.Write(value: (byte)FactKind.Annotation);
                        writer.Write(value: key.Name);
                        break;
                    default:
                        writer.Write(value: (byte)FactKind.Vocabulary);
                        return vocabulary.WriteFact(writer: writer, fact: fact);
                }
                break;
            case ReadKind.Write:
                return ((DocumentCatalog.IWrite)read.Position!).WritePersisted(writer: writer);
            case ReadKind.Program:
                writer.Write(value: (string)read.Position!);
                break;
            case ReadKind.Expansion:
                var child = (ChildExpansion)read.Position!;
                var index = ChildSites.Of(declaration: declaration).Index(call: child.Call);
                if (index < 0) { return false; }
                writer.Write(value: index);
                WriteDigest(writer: writer, digest: child.Stamp.Key);
                WriteDigest(writer: writer, digest: child.Stamp.Result);
                WriteDepth(writer: writer, depth: new DocumentDepth(child.Stamp.Height.Nesting, child.Stamp.Height.Expansion, child.Stamp.Height.Bindings));
                writer.Write(value: child.Stamp.Position is not null);
                if ((child.Stamp.Position is { } position) && !vocabulary.WritePosition(writer: writer, position: position)) { return false; }
                writer.Write(value: child.Stamp.ReadsOutput);
                writer.Write(value: child.Prefix.HasValue);
                child.Prefix?.Write(writer: writer);
                writer.Write(value: child.Weight);
                break;
        }
        return true;
    }

    private static Read ReadRead(BinaryReader reader, IDocumentKeptVocabulary vocabulary, SyntaxNode declaration, ReplayExpansion? replay) {
        var kind = (ReadKind)reader.ReadByte();
        var name = reader.ReadString();
        var field = ReadOptionalText(reader: reader);
        var state = (reader.ReadBoolean(), ReadOptionalText(reader: reader), ReadUnit(reader: reader), ReadUnit(reader: reader));
        var digest = ReadDigest(reader: reader);
        var offset = ReadDepth(reader: reader);
        object? position;

        switch (kind) {
            case ReadKind.ValueAt or ReadKind.ArgumentAt:
                position = vocabulary.ReadPosition(reader: reader);
                break;
            case ReadKind.Value or ReadKind.Argument:
                var steps = new MemberStep[ReadCount(reader: reader)];
                for (var index = 0; index < steps.Length; index++) { steps[index] = new MemberStep(ReadOptionalText(reader: reader), reader.ReadInt32()); }
                position = (steps.Length == 0 ? null : new MemberPath(Steps: steps));
                break;
            case ReadKind.Dimension or ReadKind.ArgumentDimension:
                position = new InferredDimension((DimensionKnowledge)reader.ReadByte(), ReadDimension(reader: reader));
                break;
            case ReadKind.Fact:
                position = (FactKind)reader.ReadByte() switch {
                    FactKind.Catalog => DocumentCatalog.CatalogFact.Read(reader: reader),
                    FactKind.AbsentCatalog => new DocumentCatalog.AbsentAnnotation(Name: reader.ReadString()),
                    FactKind.Input => new InputFact(Question: ReadInput(reader: reader)),
                    FactKind.Annotation => (DocumentAnnotation.Named(name: reader.ReadString())?.Fact ??
                        throw new InvalidDataException(message: "Unknown kept annotation.")),
                    FactKind.Vocabulary => vocabulary.ReadFact(reader: reader),
                    _ => throw new InvalidDataException(message: "Unknown kept fact owner."),
                };
                break;
            case ReadKind.Write:
                var write = DocumentCatalog.ReadWrite(reader: reader, vocabulary: vocabulary);
                if (write.ValueDigest() != digest) { throw new InvalidDataException(message: "Kept catalog write changed when decoded."); }
                position = write;
                break;
            case ReadKind.Expansion:
                if (replay is null) { throw new InvalidDataException(message: "A value record cannot reopen a statement expansion."); }
                var call = ChildSites.Of(declaration: declaration).At(index: reader.ReadInt32());
                var key = ReadDigest(reader: reader);
                var result = ReadDigest(reader: reader);
                var height = ReadDepth(reader: reader);
                var landing = (reader.ReadBoolean() ? vocabulary.ReadPosition(reader: reader) : null);
                var readsOutput = reader.ReadBoolean();
                var prefix = (reader.ReadBoolean() ? KeptValue.Read(reader: reader) : (KeptValue?)null);
                position = new ChildExpansion(Call: call, Replay: replay,
                    Stamp: new ExpansionStamp(key, result, (height.Evaluation, height.Expansion, height.Bindings), landing, readsOutput),
                    Prefix: prefix, Weight: reader.ReadInt64());
                break;
            case ReadKind.Declaration or ReadKind.Absent or ReadKind.Template:
                position = null;
                break;
            case ReadKind.Program:
                position = reader.ReadString();
                break;
            default:
                throw new InvalidDataException(message: "Unknown kept read kind.");
        }
        return new Read(kind, name, field, position, state, digest, offset);
    }

    private static DocumentDepth ReadDepth(BinaryReader reader) => new(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
    private static void WriteDepth(BinaryWriter writer, DocumentDepth depth) {
        writer.Write(value: depth.Evaluation);
        writer.Write(value: depth.Expansion);
        writer.Write(value: depth.Bindings);
    }
    private static UInt128 ReadDigest(BinaryReader reader) => new(upper: reader.ReadUInt64(), lower: reader.ReadUInt64());
    private static void WriteDigest(BinaryWriter writer, UInt128 digest) {
        writer.Write(value: (ulong)(digest >> 64));
        writer.Write(value: (ulong)digest);
    }
    private static PhysicalDimension ReadDimension(BinaryReader reader) =>
        new(reader.ReadSByte(), reader.ReadSByte(), reader.ReadSByte(), reader.ReadSByte(), reader.ReadSByte(), reader.ReadSByte());
    private static void WriteDimension(BinaryWriter writer, PhysicalDimension dimension) {
        writer.Write(value: dimension.Length);
        writer.Write(value: dimension.Time);
        writer.Write(value: dimension.Angle);
        writer.Write(value: dimension.Flux);
        writer.Write(value: dimension.Intensity);
        writer.Write(value: dimension.Temperature);
    }
    /// <summary>Reads the optional field unit of a vocabulary position.</summary>
    public static FieldUnit? ReadUnit(BinaryReader reader) =>
        (reader.ReadBoolean() ? new FieldUnit(ReadDimension(reader: reader), reader.ReadBoolean(), reader.ReadBoolean()) : null);
    /// <summary>Writes the optional field unit of a vocabulary position.</summary>
    public static void WriteUnit(BinaryWriter writer, FieldUnit? unit) {
        writer.Write(value: unit.HasValue);
        if (unit is not { } value) { return; }
        WriteDimension(writer: writer, dimension: value.Dimension);
        writer.Write(value: value.Degrees);
        writer.Write(value: value.AdmitsUnits);
    }
}
