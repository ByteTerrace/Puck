using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Assets;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Formatting;
using Puck.Transpiler.Units;
using static Puck.Transpiler.Lowering.DocumentCatalogDigests;

namespace Puck.Transpiler.Lowering;

/// <summary>What a lookup in a <see cref="DocumentBindings{TValue}"/> reads.</summary>
internal enum DocumentBindingRole : byte {
    /// <summary>Nothing an evaluation's value depends on: the scope a template argument is evaluated in.</summary>
    None,
    /// <summary>A constant's declaration: a <c>let</c>'s expression, a function, a template argument.</summary>
    Declaration,
    /// <summary>A local's lowered value.</summary>
    Local,
}

/// <summary>A question about state outside a compilation's bindings (a catalog or another annotation a scope holds, a
/// file the compile read) whose answer an evaluation depends on, which a kept evaluation's proof asks again
/// (<see cref="DocumentKeptEvaluations.NoteFact"/>).</summary>
/// <remarks>Two facts that are equal ask the same question. A fact holds nothing of the compilation that asked it, since
/// a record outlives its compilation.</remarks>
public interface IDocumentFact {
    /// <summary>Gets whether the question reads from compile-wide state shared by module scopes.</summary>
    bool Shared => false;
    /// <summary>Gets whether the question reads the partially lowered output.</summary>
    bool ReadsOutput => false;
    /// <summary>Gets whether the question reads the compilation it is asked in; one that reads only what lies outside
    /// every compilation (the file system) is asked alike in any scope.</summary>
    bool ReadsScope => true;

    /// <summary>Notes the question as read again in <paramref name="scope"/> once a proof asked it there and found the
    /// answer its record holds: every evaluation recorded around the proof rests on it too.</summary>
    /// <param name="scope">The scope the proof asked in.</param>
    void NoteProved(DocumentScope scope) => DocumentKeptEvaluations.NoteFact(fact: this, scope: scope);
    /// <summary>Returns the answer to the question in <paramref name="scope"/>, as a digest that is equal exactly when the
    /// answer is.</summary>
    /// <param name="scope">The scope the question is asked in; its annotations hold what is asked about.</param>
    /// <returns>The answer's digest.</returns>
    UInt128 Ask(DocumentScope scope);
    /// <summary>Returns the answer from the document as it stood before the given overlay began.</summary>
    /// <param name="scope">The scope asking the question.</param>
    /// <param name="overlay">The expansion's overlay, or null to read the current document.</param>
    /// <returns>The answer's digest.</returns>
    UInt128 Ask(DocumentScope scope, JsonObject? overlay) => Ask(scope: scope);
}

/// <summary>The clock a binding frame is stamped with when it is made: a count per thread under a prefix that names the
/// thread, so a kept evaluation tells the frames it made (on its own thread, since it began) from every other.</summary>
internal static class DocumentBindingSerials {
    private const int ThreadShift = 40;

    private static long Threads;
    [ThreadStatic]
    private static long NextSerial;

    /// <summary>Returns the serial the next frame made on this thread takes, and advances the clock.</summary>
    public static long Next() {
        var next = Peek();

        NextSerial = (next + 1);
        return next;
    }
    /// <summary>Returns the serial the next frame made on this thread will take.</summary>
    public static long Peek() {
        if (NextSerial == 0) { NextSerial = (Interlocked.Increment(location: ref Threads) << ThreadShift); }
        return NextSerial;
    }
    /// <summary>Returns whether a frame stamped <paramref name="serial"/> was made on the thread that read
    /// <paramref name="since"/>, at or after that reading.</summary>
    public static bool MadeSince(long serial, long since) => ((((serial ^ since) >> ThreadShift) == 0) && (serial >= since));
}
/// <summary>A value bound by need (a call's argument, a block's <c>let</c>), as kept evaluations see it: when it was
/// bound, and which frames saw its evaluation (<see cref="DocumentKeptEvaluations.ByNeed"/>), so a frame that reads the
/// value without having seen what it read is not kept.</summary>
/// <param name="boundAt">The serial the binding took on its thread's clock (<see cref="DocumentBindingSerials.Next"/>).</param>
internal sealed class DocumentByNeed(long boundAt) {
    // The frames that saw every evaluation of the value so far. Most values are seen by at most one frame.
    private long m_seenBy = -1;

    private long[]? m_seenTogether;

    /// <summary>Gets the serial the binding took when it was bound: a frame begun at or after it is inside the call.</summary>
    public long BoundAt { get; } = boundAt;

    /// <summary>Gets the binding's values as its reads took them, by field and destination, whichever scope read them
    /// (<see cref="DocumentScope.TryEvaluateBinding(string, string?, out DocumentValue?, DocumentKeptEvaluations.Selection?)"/>).</summary>
    public DocumentBindingMemo Values => (field ??= new());

    /// <summary>Stamps one evaluation of the value with the frames that saw it, keeping only the frames that saw every
    /// evaluation.</summary>
    /// <param name="seen">The identities of the frames that see this evaluation.</param>
    public void Stamp(List<long> seen) {
        if (m_seenBy == 0) { return; }
        if (seen.Count == 0) { SetSeen(first: 0, together: null); return; }
        if (m_seenBy == -1) { SetSeen(first: seen[0], together: ((seen.Count == 1) ? null : seen.ToArray())); return; }
        if (m_seenTogether is null) {
            if (!seen.Contains(item: m_seenBy)) { SetSeen(first: 0, together: null); }
            return;
        }
        var count = 0;
        var first = 0L;

        foreach (var id in m_seenTogether) {
            if (!seen.Contains(item: id)) { continue; }
            if (count++ == 0) { first = id; }
        }
        if (count == m_seenTogether.Length) { return; }
        long[]? together = null;

        if (count > 1) {
            together = new long[count];
            var index = 0;

            foreach (var id in m_seenTogether) {
                if (seen.Contains(item: id)) { together[index++] = id; }
            }
        }
        SetSeen(first: first, together: together);
    }

    private void SetSeen(long first, long[]? together) {
        if (DocumentKeptEvaluations.Proving) {
            DocumentKeptEvaluations.NoteProofMutation(owner: this, previous: m_seenTogether, serial: m_seenBy, restore: static (owner, _, previous, serial) => {
                var binding = ((DocumentByNeed)owner);

                (binding.m_seenBy, binding.m_seenTogether) = (serial, ((long[]?)previous));
            });
        }
        (m_seenBy, m_seenTogether) = (first, together);
    }

    /// <summary>Returns whether a frame saw every evaluation of the value.</summary>
    /// <param name="frame">The frame's identity.</param>
    /// <returns><see langword="true"/> when the value was evaluated and the frame saw each evaluation.</returns>
    public bool WasSeenBy(long frame) => ((m_seenBy == frame) || ((m_seenTogether is not null) && (Array.IndexOf(array: m_seenTogether, value: frame) >= 0)));
}

/// <summary>
/// Keeps functions, document bindings and statement template expansions across compiles. Each record holds the
/// reads its evaluation made and the work and depths it charged. Its key covers the declaration and call,
/// with the base path, position and vocabulary. A template key also covers the authored spans and its landing
/// context because its result carries source origins.
/// <para>
/// The proof asks each read again in order. It asks a call's own parameter and template binding reads in the new
/// invocation. Other lexical reads must resolve in the document's constants or in bindings the evaluation made.
/// <see cref="ByNeed"/> assigns a deferred evaluation's reads and work to callers outside the call that bound it.
/// </para>
/// <para>
/// A template's result is its overlay, source entries and member origins. Catalog writes are journaled with the
/// reads that observe them. A successful proof leaves the writes in place and returns a copy of the result.
/// A failed proof rewinds its changes before lowering. Diagnostics and untracked state prevent keeping.
/// </para>
/// </summary>
public sealed partial class DocumentKeptEvaluations {
    /// <summary>The most distinct calls and bindings a session keeps.</summary>
    public const int DefaultCapacity = (1 << 17);
    /// <summary>The most bytes, estimated, a session's kept evaluations hold.</summary>
    public const long DefaultWeightCapacity = (256L << 20);

    // The least work an evaluation charges to be kept: below it, proving a record costs about what evaluating does.
    private const int MinimumWork = 8;
    // The most records one call or binding keeps, newest first: the values it read before and after an edit.
    private const int MostVariants = 4;
    // How many recorded evaluations of one declaration in a row go unkept (too small, or reading what no record holds)
    // before the door stops recording it and evaluates it as it stands.
    private const int UnkeptLimit = 4;
    // How many times in a row every variant of one key may fail its proof while all are held before the key is
    // evaluated as it stands.
    private const int MissedLimit = (MostVariants * 2);

    private readonly CodeDerivedCache<Key, Kept[]> m_kept;

    // Each key whose variants, all held, last failed their proofs, by its digest, with how many times in a row.
    private readonly ConcurrentDictionary<UInt128, int> m_missed = new();
    // The consecutive unkept evaluations of each overlay key or value declaration.
    private readonly ConcurrentDictionary<UInt128, int> m_unkept = new();

    /// <summary>Initializes a new instance of the <see cref="DocumentKeptEvaluations"/> class, keeping nothing.</summary>
    /// <param name="capacity">The most calls and bindings kept.</param>
    /// <param name="weightCapacity">The most bytes, estimated, the kept values and records hold.</param>
    public DocumentKeptEvaluations(int capacity = DefaultCapacity, long weightCapacity = DefaultWeightCapacity) {
        m_kept = new(capacity: capacity, weigh: static variants => variants.Sum(selector: static kept => kept.Weight), weightCapacity: weightCapacity);
    }

    /// <summary>Gets how many calls and bindings are kept.</summary>
    public int Count => m_kept.Count;

    /// <summary>Forgets every kept call and binding, and what the door learned of the keys it stopped recording; a later
    /// compile evaluates them again, or reads them from a persistent store that holds them.</summary>
    public void Clear() {
        m_kept.Clear();
        m_missed.Clear();
        m_unkept.Clear();
    }

    // A kept evaluation's identity: the digest of its kind, declaration, field, base path and arguments, and the two
    // things the digest cannot spell, compared by identity: the position it lowers at and the vocabulary.
    private readonly record struct Key(UInt128 Digest, object? Position, IDocumentVocabulary Vocabulary);
    private readonly record struct CallSpelling(CallExpressionNode Call, IReadOnlyList<TemplateParameterNode> Parameters, int[] Bound);

    /// <summary>Identifies a statement expansion and the result its enclosing expansion used.</summary>
    /// <param name="Key">The child door's key.</param>
    /// <param name="Result">The overlay and its provenance.</param>
    /// <param name="Height">The nesting reached past the child's door.</param>
    /// <param name="Position">The vocabulary position at the door.</param>
    /// <param name="ReadsOutput">Whether the child asks about the output preceding it.</param>
    public readonly record struct ExpansionStamp(UInt128 Key, UInt128 Result, (int Nesting, int Expansion, int Bindings) Height, object? Position, bool ReadsOutput);

    /// <summary>Reopens a child expansion at the caller's position in the enclosing overlay.</summary>
    /// <param name="call">The child's invocation.</param>
    /// <param name="landing">Where the enclosing overlay lands.</param>
    /// <param name="scope">The caller's reconstructed scope.</param>
    /// <param name="prefix">The enclosing overlay's output immediately before this child, when its facts read it.</param>
    /// <returns>The current expansion stamp, or null when the expansion cannot be proved.</returns>
    public delegate ExpansionStamp? ReplayExpansion(CallExpressionNode call, JsonObject landing, DocumentScope scope, JsonObject? prefix);

    private sealed record ChildExpansion(CallExpressionNode Call, ReplayExpansion Replay, ExpansionStamp Stamp, KeptValue? Prefix, long Weight);

    // Only the receiver's binding read receives this token. Selector expressions have their own reads.
    internal sealed class Selection {
        // The first step a read takes is held inline, as most reads take one; later steps spill to a list.
        private (DocumentValue From, MemberStep Step, DocumentValue? To) m_first;
        private List<(DocumentValue From, MemberStep Step, DocumentValue? To)>? m_more;
        private bool m_walked;

        public DocumentValue? Result { get; set; }

        // A member or element the read took, by the name or position it took it at: a value shared at two places is
        // read at the one the read named.
        public void Walked(DocumentValue from, string? name, int index, DocumentValue? to) {
            var step = (from, new MemberStep(Index: index, Name: name), to);

            if (!m_walked) {
                (m_first, m_walked) = (step, true);
            } else {
                (m_more ??= []).Add(item: step);
            }
        }
        // The steps the read took from `root` to its result, or null when it reached the result some other way.
        public MemberStep[]? From(DocumentValue root) {
            if (!m_walked || (Result is null) || ReferenceEquals(objA: root, objB: Result)) { return null; }
            var steps = new List<MemberStep>();
            var current = root;

            for (var at = -1; (at < (m_more?.Count ?? 0)); at++) {
                var (from, step, to) = ((at < 0) ? m_first : m_more![at]);

                if (!ReferenceEquals(objA: from, objB: current)) { continue; }
                steps.Add(item: step);
                current = to;
                if (ReferenceEquals(objA: current, objB: Result)) { return [.. steps]; }
            }
            return null;
        }
    }
    internal readonly record struct MemberStep(string? Name, int Index);

    private sealed record MemberPath(MemberStep[] Steps) {
        public static MemberPath? From(DocumentValue? root, Selection selection) =>
            (((root is not null) && (selection.From(root: root) is { } steps)) ? new MemberPath(Steps: steps) : null);
        public DocumentValue? Read(DocumentValue? node) {
            foreach (var step in Steps) {
                node = ((step.Name is { } name)
                    ? ((node is DocumentObject obj) ? obj[name] : null)
                    : (((node is DocumentArray array) && (step.Index < array.Count)) ? array[step.Index] : null));
                if (node is null) { return null; }
            }
            return node;
        }
    }
    private enum ReadKind : byte {
        Declaration,
        Absent,
        Value,
        ValueAt,
        // A kept call's read of one of its own parameters' values, proved again in the new call's body scope.
        Argument,
        ArgumentAt,
        // A question about the compilation's state outside its bindings (IDocumentFact, held as the read's position),
        // asked again in the declaration's scope.
        Fact,
        Write,
        Template,
        Dimension,
        ArgumentDimension,
        Expansion,
        // The program a let, or an element of one at the read's position (DocumentWritten.Path), closes into for places of
        // a kind (NoteProgram), closed again in the declaration's scope.
        Program,
    }
    // One read a recorded evaluation made, as it is proved again: the name, the field and position it was read for (a
    // fact read's position is the fact), the field being evaluated when it was read (which decides whether a binding
    // evaluated by the read checks its dimension), and the digest of what it found.
    private readonly record struct Read(ReadKind Kind, string Name, string? Field, object? Position, (bool Evaluating, string? Field, FieldUnit? Destination, FieldUnit? Active) State, UInt128 Digest, DocumentDepth Offset);
    // A read as a recording holds it, the declaration or value it found still a node.
    private readonly record struct Found(ReadKind Kind, string Name, string? Field, object? Position, (bool Evaluating, string? Field, FieldUnit? Destination, FieldUnit? Active) State, object? Node, DocumentDepth Offset = default) {
        public (ReadKind, string, string?, object?, FieldUnit?, DocumentDepth) Identity => (Kind, Name, Field, Position, State.Active, Offset);
    }
    private readonly record struct RecordingMark(Recorder Frame, int Reads, int FactStart, int Excluded, bool Tainted) {
        public void Restore() {
            (Frame.Excluded, Frame.Tainted) = (Excluded, Tainted);
            if (Frame.Reads.Count == Reads) { return; }
            var crossedWrite = (Frame.FactStart != FactStart);

            for (var index = Reads; (index < Frame.Reads.Count); index++) {
                var read = Frame.Reads[index];

                if (read.Kind == ReadKind.Fact) {
                    if (!crossedWrite) { _ = Frame.Facts.Remove(item: ((IDocumentFact)read.Position!)); }
                } else if (read.Kind is not (ReadKind.Write or ReadKind.Expansion)) {
                    _ = Frame.Seen.Remove(item: read.Identity);
                }
            }
            Frame.Reads.RemoveRange(index: Reads, count: (Frame.Reads.Count - Reads));
            if (crossedWrite) {
                Frame.FactStart = FactStart;
                Frame.Facts.Clear();
                for (var index = FactStart; (index < Reads); index++) {
                    var read = Frame.Reads[index];

                    if (read.Kind == ReadKind.Fact) { _ = Frame.Facts.Add(item: ((IDocumentFact)read.Position!)); }
                }
            }
        }
    }
    // A record of one evaluation.
    private sealed class Kept(Read[] reads, UInt128[] expanded, int work, DocumentDepth height, KeptValue value, KeyValuePair<string, SourceOrigin>[] entries, long weight, long argumentTrial) {
        public Action? DiskUse;

        public Read[] Reads { get; } = reads;
        public UInt128[] Expanded { get; } = expanded;
        public int Work { get; } = work;
        public DocumentDepth Height { get; } = height;
        public KeptValue Value { get; } = value;
        public KeyValuePair<string, SourceOrigin>[] Entries { get; } = entries;
        public long Weight { get; } = weight;
        public long ArgumentTrial { get; } = argumentTrial;

        public UInt128 ResultDigest { get; set; }

        public bool ReadsOutput { get; } = reads.Any(predicate: static read => (read.Position is IDocumentFact { ReadsOutput: true } or ChildExpansion { Stamp.ReadsOutput: true }));
    }
    // A record a node of a kept value carries, at the node's place in a preorder walk of the value.
    private readonly record struct Mark(int Index, string? WrittenBeside, KeyValuePair<string, (string? SourcePath, SourceSpan Span)>[]? Origins);
    // What one evaluation in flight records: a frame per kept evaluation, nested as they nest, and a barrier frame for an
    // evaluation that reads for itself. A barrier hides the frames under it that began at or after its threshold: every
    // frame for a binding's own evaluation (long.MinValue), which is read as a value; and for a by-need argument's
    // evaluation, the frames begun at or after it was bound (the call reading it, and everything inside that call),
    // while the frames outside the call see the argument's reads as their own.
    // Each thread keeps the recorders its evaluations finished with, so a recording allocates its collections once. A
    // recorder a large evaluation grew past MostSpareStorage entries in any collection is let go with that storage: kept,
    // it held the storage for the thread's life (73 MB after one compile reading 50,000 constants, 116 MB in a release
    // that had finished compiling).
    private sealed class Recorder {
        private const int MostSpare = 64;
        private const int MostSpareStorage = 1024;

        [ThreadStatic]
        private static Stack<Recorder>? Spare;
        [ThreadStatic]
        private static long NextId;

        public bool Barrier { get; private set; }
        public Recorder? Parent { get; private set; }
        // A frame's identity on its thread, never reused, which a by-need binding is stamped with (DocumentByNeed).
        public long Id { get; private set; }
        public long Since { get; private set; }
        // For a barrier, the least serial a frame under it must have begun at to be hidden from inside it.
        public long Threshold { get; private set; }
        // For a kept call, the serial its parameters were bound at (DocumentByNeed.BoundAt); otherwise long.MinValue.
        public long ArgumentsAt { get; private set; }
        // Whether the kept call's key holds its parameters' values, so reading them is no read its record proves.
        public bool ArgumentsKeyed { get; private set; }
        public int Excluded { get; set; }
        public bool Tainted { get; set; }
        public int Work { get; private set; }
        // The annotations of the scope a kept evaluation's proof asks its facts in; null for a barrier.
        public DocumentAnnotations? Annotations { get; private set; }
        // The position the kept evaluation's key was made at (DocumentLowering.MemberContext).
        public object? Position { get; private set; }
        public DocumentEvaluationBudget? Budget { get; private set; }
        public DocumentBindings<ExpressionNode>? DeclarationConstants { get; private set; }
        public DocumentDepth Depth { get; set; }
        public IReadOnlyDictionary<string, SourceOrigin>? Entries { get; private set; }
        public long InvocationFrame { get; private set; }
        public DocumentDepth Offset => (Budget!.Depth - Depth);
        public JsonObject? Overlay { get; private set; }
        public string? Pointer { get; private set; }
        public DocumentScope? Scope { get; private set; }
        public Dictionary<string, TemplateNode>? Templates { get; private set; }

        public HashSet<JsonObject> OriginTargets { get; } = new(comparer: ReferenceEqualityComparer.Instance);
        public List<Found> Reads { get; } = [];
        // Binding reads stay indexed across writes. Facts stay indexed until a write can change their answers.
        public HashSet<(ReadKind Kind, string Name, string? Field, object? Position, FieldUnit? Active, DocumentDepth Offset)> Seen { get; } = [];
        public HashSet<IDocumentFact> Facts { get; } = [];

        public int FactStart { get; set; }

        public HashSet<SyntaxNode> ExpandedNodes { get; } = new(comparer: ReferenceEqualityComparer.Instance);
        public HashSet<UInt128> ExpandedDigests { get; } = [];

        // Whether any collection holds storage for more than a spare keeps.
        private bool Grown => ((Reads.Capacity > MostSpareStorage) || (Seen.Capacity > MostSpareStorage) || (Facts.Capacity > MostSpareStorage) ||
            (OriginTargets.Capacity > MostSpareStorage) || (ExpandedNodes.Capacity > MostSpareStorage) || (ExpandedDigests.Capacity > MostSpareStorage));

        public RecordingMark Mark() => new(Frame: this, Reads: Reads.Count, FactStart: FactStart, Excluded: Excluded, Tainted: Tainted);
        public void ForgetFacts() {
            FactStart = Reads.Count;
            Facts.Clear();
        }
        public static Recorder Rent(Recorder? parent, bool barrier, long since, int work, long threshold = long.MinValue, long argumentsAt = long.MinValue, bool argumentsKeyed = false, DocumentScope? scope = null, DocumentScope? declaration = null, JsonObject? overlay = null, IReadOnlyDictionary<string, SourceOrigin>? entries = null, object? position = null) {
            var recorder = (((Spare is { Count: > 0 } spare) ? spare.Pop() : null) ?? new Recorder());

            (recorder.Parent, recorder.Barrier, recorder.Since, recorder.Work, recorder.Excluded, recorder.Tainted, recorder.Annotations, recorder.Templates) =
                (parent, barrier, since, work, 0, false, scope?.Annotations, scope?.Templates);
            (recorder.Id, recorder.Threshold, recorder.ArgumentsAt, recorder.ArgumentsKeyed) = (++NextId, threshold, argumentsAt, argumentsKeyed);
            (recorder.Overlay, recorder.Entries, recorder.InvocationFrame) = (overlay, entries, (scope?.Constants.FrameSerial ?? long.MinValue));
            recorder.Budget = scope?.Budget;
            recorder.Position = position;
            recorder.Scope = scope;
            recorder.Pointer = scope?.CurrentPointer;
            recorder.DeclarationConstants = declaration?.Constants;
            return recorder;
        }
        public static void Return(Recorder recorder) {
            recorder.Parent = null;
            recorder.Id = 0;
            recorder.Annotations = null;
            recorder.Position = null;
            recorder.Templates = null;
            recorder.Budget = null;
            recorder.Scope = null;
            recorder.Pointer = null;
            recorder.DeclarationConstants = null;
            recorder.Overlay = null;
            recorder.Entries = null;
            recorder.OriginTargets.Clear();
            recorder.Reads.Clear();
            recorder.Seen.Clear();
            recorder.Facts.Clear();
            recorder.FactStart = 0;
            recorder.ExpandedNodes.Clear();
            recorder.ExpandedDigests.Clear();
            if (recorder.Grown) { return; }
            if ((Spare ??= new()).Count < MostSpare) { Spare.Push(item: recorder); }
        }
    }

    [ThreadStatic]
    private static Recorder? Top;
    // The by-need binding whose value a binding read is about to take (DocumentScope.TryEvaluateBinding), which records
    // the read itself (ReadByNeed), so the by-need door it reaches does not judge the read again.
    [ThreadStatic]
    private static DocumentByNeed? Announced;
    [ThreadStatic]
    private static List<long>? SeenScratch;
    [ThreadStatic]
    private static List<ProofChange>? ProofUndo;
    [ThreadStatic]
    private static int ProofDepth;
    [ThreadStatic]
    private static long ProofSince;
    [ThreadStatic]
    private static int BindingProofDepth;
    [ThreadStatic]
    private static List<RecordingMark>? ProofFrames;

    private sealed class Unproven : Exception;
    private readonly record struct ProofChange(object Owner, object? Key, object? Previous, long Serial, Action<object, object?, object?, long> Restore) {
        public void Undo() => Restore(arg1: Owner, arg2: Key, arg3: Previous, arg4: Serial);
    }

    internal static bool Proving => (ProofDepth != 0);

    internal static void NoteProofMutation(object owner, Action<object, object?, object?, long> restore, object? key = null, object? previous = null, long serial = 0) =>
        ProofUndo!.Add(item: new ProofChange(Key: key, Owner: owner, Previous: previous, Restore: restore, Serial: serial));
    internal static void NoteProofInsertion<TKey, TValue>(Dictionary<TKey, TValue> table, TKey key) where TKey : notnull =>
        NoteProofMutation(owner: table, key: key, restore: static (owner, key, _, _) => ((Dictionary<TKey, TValue>)owner).Remove(key: ((TKey)key!)));
    internal static void NoteProofAssignment<TKey, TValue>(Dictionary<TKey, TValue> table, TKey key) where TKey : notnull {
        if (table.TryGetValue(key: key, value: out var previous)) {
            NoteProofMutation(owner: table, key: key, previous: previous,
                restore: static (owner, key, previous, _) => ((Dictionary<TKey, TValue>)owner)[((TKey)key!)] = ((TValue)previous!));
        } else {
            NoteProofInsertion(key: key, table: table);
        }
    }

    private static void TrackSet<T>(Recorder frame, HashSet<T> set, T item, bool add) {
        if (!(add ? set.Add(item: item) : set.Remove(item: item)) || !Proving) { return; }
        NoteProofMutation(owner: frame, key: item, previous: set, serial: frame.Id,
            restore: (add
                ? static (owner, key, set, serial) => { if (((Recorder)owner).Id == serial) { _ = ((HashSet<T>)set!).Remove(item: ((T)key!)); } }
        : static (owner, key, set, serial) => { if (((Recorder)owner).Id == serial) { _ = ((HashSet<T>)set!).Add(item: ((T)key!)); } }));
    }
    private static void NoteExpanded(Recorder frame, IEnumerable<UInt128> digests) {
        if (!Proving) { frame.ExpandedDigests.UnionWith(other: digests); return; }
        foreach (var digest in digests) { TrackSet(frame: frame, set: frame.ExpandedDigests, item: digest, add: true); }
    }
    private static bool ProveBinding(Read read, DocumentScope scope, DocumentScope? body, DocumentEvaluationBudget budget) {
        using var state = DocumentLowering.InFieldState(state: read.State);
        var asked = ((read.Kind is ReadKind.Argument or ReadKind.ArgumentAt) ? body : scope);

        if (asked is null) { return false; }
        BindingProofDepth++;
        try {
            DocumentValue? value;
            var found = ((read.Kind is ReadKind.ValueAt or ReadKind.ArgumentAt)
                ? asked.TryLowerBindingAtHeld(fieldKey: read.Field, name: read.Name, position: read.Position!, value: out value)
                : asked.TryEvaluateBinding(fieldKey: read.Field, name: read.Name, value: out value));

            if (read.Position is MemberPath path) { value = path.Read(node: value); }
            return (found && (ValueDigest(budget: budget, node: value) == read.Digest));
        } finally {
            BindingProofDepth--;
        }
    }
    // The first frame at or under `frame` that a read on this thread reaches, `threshold` carrying the barriers passed:
    // a frame begun at or after the least threshold of the barriers above it is hidden.
    private static Recorder? Visible(Recorder? frame, ref long threshold) {
        for (; (frame is not null); frame = frame.Parent) {
            if (frame.Barrier) {
                threshold = Math.Min(val1: threshold, val2: frame.Threshold);
                if (threshold == long.MinValue) { return null; }
                continue;
            }
            if (!frame.Tainted && (frame.Since < threshold)) { return frame; }
        }
        return null;
    }

    /// <summary>Gets whether an evaluation on this thread is being recorded, so a reader notes its read.</summary>
    internal static bool Recording {
        get {
            var threshold = long.MaxValue;

            return (Visible(frame: Top, threshold: ref threshold) is not null);
        }
    }

    /// <summary>Gets whether an output read can affect a recording or a binding proof.</summary>
    public static bool ObservesOutput => ((BindingProofDepth != 0) || Recording);

    /// <summary>Marks every evaluation being recorded on this thread as one that read something its record cannot
    /// hold, so it is not kept.</summary>
    internal static void Taint() {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            frame.Tainted = true;
        }
    }

    /// <summary>Notes a use of state made at <paramref name="serial"/> that no record can hold (a write to a binding frame,
    /// a read of a cache entry derived from reads of its own): an evaluation being recorded that began after it is not
    /// kept, since it did not make that state or see the reads that made it, and a proof that uses it fails.</summary>
    /// <param name="serial">The serial taken on the thread's clock when the state was made (<see cref="MadeNow"/>).</param>
    public static void NoteMadeAt(long serial) {
        if (Proving && !DocumentBindingSerials.MadeSince(serial: serial, since: ProofSince)) { throw new Unproven(); }
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if (!DocumentBindingSerials.MadeSince(serial: serial, since: frame.Since)) { frame.Tainted = true; }
        }
    }
    /// <summary>Takes the serial state made now is stamped with, for <see cref="NoteMadeAt"/>.</summary>
    /// <returns>The serial.</returns>
    public static long MadeNow() => DocumentBindingSerials.Next();

    /// <summary>Notes a lookup of a name: what it found, or that it found nothing, in a frame each evaluation being
    /// recorded did not make, is one of its reads. The evaluation can prove the lookup only through its declaration's
    /// constants and the frames it made above them.</summary>
    internal static void NoteBinding(object bindings, string name, bool found, DocumentBindingRole role, long serial, object? value) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            var owned = DocumentBindingSerials.MadeSince(serial: serial, since: frame.Since);

            if ((role == DocumentBindingRole.Local) && owned) { continue; }
            // A local the evaluation did not bind is a value it captured, which nothing keyed it by; a constant a scope
            // outside the document's own bound is one no proof asks again.
            if ((role == DocumentBindingRole.Local) || (bindings is not DocumentBindings<ExpressionNode> constants) ||
                !constants.Reaches(declaration: frame.DeclarationConstants!, since: frame.Since)) {
                frame.Tainted = true;
                continue;
            }
            if (found && owned) { continue; }
            var kind = (found ? ReadKind.Declaration : ReadKind.Absent);

            Add(frame: frame, read: new Found(Field: null, Kind: kind, Name: name, Node: value, Position: null, State: default));
        }
    }
    /// <summary>Notes a binding's value taken for <paramref name="field"/> at <paramref name="position"/> (at no
    /// position when <see langword="null"/>): one of the reads of each evaluation being recorded that did not bind
    /// it. A by-need binding's value is noted by <see cref="ReadByNeed"/>.</summary>
    internal static void NoteValue(string name, string? field, object? position, long serial, DocumentBindingValue value, Selection? selection = null) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            var kind = ((position is null) ? ReadKind.Value : ReadKind.ValueAt);

            if (DocumentBindingSerials.MadeSince(serial: serial, since: frame.Since)) {
                if ((frame.Overlay is null) || (frame.InvocationFrame != serial)) {
                    frame.Tainted = true;
                    continue;
                }
                kind = ((position is null) ? ReadKind.Argument : ReadKind.ArgumentAt);
            }
            Add(frame: frame, read: new Found(Field: field, Kind: kind, Name: name, Node: value.Node, Position: (position ?? selection), State: DocumentLowering.FieldState, Offset: frame.Offset));
        }
    }
    /// <summary>Notes the program a let, or the element of it at <paramref name="path"/>, closes into, taken from its kept
    /// closing (<see cref="DocumentWritten"/>): one of the reads of each evaluation being recorded that did not bind it,
    /// which its proof closes again (<see cref="DocumentLowering.TryWrittenProgram"/>). The closing's own reads are its
    /// own, never the reader's.</summary>
    internal static void NoteProgram(string name, string path, long serial, UInt128 digest) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if (DocumentBindingSerials.MadeSince(serial: serial, since: frame.Since)) {
                frame.Tainted = true;
                continue;
            }
            Add(frame: frame, read: new Found(Field: null, Kind: ReadKind.Program, Name: name, Node: digest, Position: path, State: DocumentLowering.FieldState, Offset: frame.Offset));
        }
    }
    /// <summary>Gets whether an evaluation being recorded on this thread began before the binding frame stamped
    /// <paramref name="serial"/> was made: one that made the binding itself, which a read of the binding's kept closing
    /// cannot stand for (<see cref="NoteProgram"/>), so the binding is closed where it is read.</summary>
    internal static bool RecordsMadeSince(long serial) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if (DocumentBindingSerials.MadeSince(serial: serial, since: frame.Since)) { return true; }
        }
        return false;
    }

    // Closes a read program again where the declaration stands, as NoteProgram noted it.
    private static bool ProveProgram(Read read, DocumentScope scope) {
        using var state = DocumentLowering.InFieldState(state: read.State);

        BindingProofDepth++;
        try {
            return (DocumentLowering.TryWrittenProgram(name: read.Name, path: ((string)read.Position!), program: out var program, scope: scope) &&
                (DocumentWritten.Digest(program: program) == read.Digest));
        } finally {
            BindingProofDepth--;
        }
    }

    internal static void NoteTemplate(DocumentScope scope, string name, TemplateNode? template) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if (!ReferenceEquals(objA: frame.Templates, objB: scope.Templates)) {
                frame.Tainted = true;
            } else {
                Add(frame: frame, read: new Found(Field: null, Kind: ReadKind.Template, Name: name, Node: template, Position: null, State: default));
            }
        }
    }
    internal static void NoteDimension(string name, DocumentByNeed? deferred, DocumentByNeed? evidence, InferredDimension value) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            var kind = ReadKind.Dimension;

            if (deferred is not null) {
                if (deferred.BoundAt == frame.ArgumentsAt) {
                    kind = ReadKind.ArgumentDimension;
                } else {
                    if (evidence?.WasSeenBy(frame: frame.Id) != true) { frame.Tainted = true; }
                    continue;
                }
            }
            Add(frame: frame, read: new Found(Field: null, Kind: kind, Name: name, Node: value, Position: null, State: default, Offset: frame.Offset));
        }
    }

    /// <summary>Notes a read of scoped state whose lifetime is bounded by a statement overlay.</summary>
    public static void NoteOverlayState() {
        if (BindingProofDepth != 0) { throw new Unproven(); }
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if (frame.Overlay is null) { frame.Tainted = true; }
        }
    }
    /// <summary>Notes that the evaluation being lowered in <paramref name="scope"/> read the compilation's state outside
    /// its bindings, as <paramref name="fact"/> asks it there: one of the reads of every evaluation being recorded, which
    /// its proof asks again. An evaluation whose proof would ask in other annotations than <paramref name="scope"/>'s
    /// cannot ask it again, so it is not kept. Asks nothing while nothing is recorded.</summary>
    /// <param name="scope">The scope the read was made in.</param>
    /// <param name="fact">The question the read asked.</param>
    public static void NoteFact(DocumentScope scope, IDocumentFact fact) {
        ArgumentNullException.ThrowIfNull(argument: scope);
        ArgumentNullException.ThrowIfNull(argument: fact);
        if ((BindingProofDepth != 0) && fact.ReadsOutput) { throw new Unproven(); }
        var threshold = long.MaxValue;
        JsonObject? askedOverlay = null;
        object? answer = null;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if (fact.ReadsScope && !(fact.Shared ? ReferenceEquals(objA: frame.Budget, objB: scope.Budget) : ReferenceEquals(objA: frame.Annotations, objB: scope.Annotations))) {
                frame.Tainted = true;
                continue;
            }
            if (!frame.Facts.Contains(item: fact)) {
                if ((answer is null) || (fact.ReadsOutput && !ReferenceEquals(objA: askedOverlay, objB: frame.Overlay))) {
                    askedOverlay = frame.Overlay;
                    answer = fact.Ask(overlay: askedOverlay, scope: scope);
                }
                _ = frame.Facts.Add(item: fact);
                frame.Reads.Add(item: new Found(Field: null, Kind: ReadKind.Fact, Name: string.Empty, Node: answer, Position: fact, State: default));
            }
        }
    }

    /// <summary>Notes a read of a position (<see cref="DocumentAnnotationKind.Context"/>) held at
    /// <paramref name="serial"/>: nothing to an evaluation that held it itself, nor to one whose key holds it (the
    /// position its key is made at); a fact to every other evaluation being recorded, which its proof asks again where
    /// it is served, or, when the key cannot digest the value, a read it cannot hold.</summary>
    internal static void NoteContext(DocumentAnnotation key, long serial, object? value) {
        var threshold = long.MaxValue;
        UInt128? answer = null;
        var asked = false;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if (DocumentBindingSerials.MadeSince(serial: serial, since: frame.Since) || (key.IsPosition && Equals(objA: value, objB: frame.Position))) { continue; }
            if (!asked) { (answer, asked) = (key.DigestOf(value: value), true); }
            if (answer is not { } digest) {
                frame.Tainted = true;
            } else if (frame.Facts.Add(item: key.Fact)) {
                frame.Reads.Add(item: new Found(Field: null, Kind: ReadKind.Fact, Name: string.Empty, Node: digest, Position: key.Fact, State: default));
            }
        }
    }

    // A file the compile read, as a kept evaluation's proof asks it again: the current answer CompileInputs gives the
    // same question, which proving records as the compile's read (CompileInputs.Answer).
    internal sealed record InputFact(CompileInput Question) : IDocumentFact {
        public bool ReadsScope => false;

        public UInt128 Ask(DocumentScope scope) {
            try {
                return DigestOf(input: CompileInputs.Answer(question: Question));
            } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) {
                return UInt128.MaxValue;
            }
        }
        // The answer's digest: what was learned (a kind) and its content or listing hash.
        public static UInt128 DigestOf(CompileInput input) => Texts(texts: [((int)input.Kind).ToString(provider: CultureInfo.InvariantCulture), input.ContentHash]);
    }

    // Tells every evaluation being recorded on this thread each file a read through CompileInputs learned, as a fact.
    private sealed class InputObserver : ICompileInputObserver {
        public static InputObserver Instance { get; } = new();

        public void Read(CompileInput input) {
            var threshold = long.MaxValue;
            InputFact? fact = null;
            var answer = UInt128.Zero;

            for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
                if (fact is null) { (fact, answer) = (new InputFact(Question: input.Question), InputFact.DigestOf(input: input)); }
                if (frame.Facts.Add(item: fact)) {
                    frame.Reads.Add(item: new Found(Field: null, Kind: ReadKind.Fact, Name: string.Empty, Node: answer, Position: fact, State: default));
                }
            }
        }
    }

    internal static void NoteWrite(DocumentCatalog catalog, DocumentCatalog.IWrite write) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            var store = (catalog.Shared ? frame.Budget?.Catalogs : frame.Annotations?.Catalogs);

            if (!ReferenceEquals(objA: store?.GetValueOrDefault(key: catalog.Name), objB: catalog)) {
                frame.Tainted = true;
            } else {
                frame.Reads.Add(item: new Found(Field: null, Kind: ReadKind.Write, Name: string.Empty, Node: null, Position: write, State: default));
                frame.ForgetFacts();
            }
        }
    }
    internal static void NoteSourceMap(SourceMap.IsolatedEntries? entries) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if ((frame.Entries is null) || (entries?.Inside(entries: frame.Entries) != true)) { frame.Tainted = true; }
        }
    }
    internal static void NoteMemberOrigin(DocumentScope scope, JsonObject target) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if ((frame.Overlay is null) || !ReferenceEquals(objA: frame.Annotations, objB: scope.Annotations)) {
                frame.Tainted = true;
            } else {
                TrackSet(frame: frame, set: frame.OriginTargets, item: target, add: true);
            }
        }
    }
    internal static void NoteMergedMembers(JsonObject source) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            TrackSet(frame: frame, set: frame.OriginTargets, item: source, add: false);
        }
    }

    /// <summary>Notes a read of the compilation's state outside its bindings that no fact can ask again
    /// (<see cref="DocumentCatalog.Opaque{T}"/>): every evaluation being recorded is left unkept.</summary>
    public static void NoteUnheld() {
        if (Proving) { throw new Unproven(); }
        if (Recording) { Taint(); }
    }

    private static void Add(Recorder frame, Found read) {
        if (frame.Seen.Add(item: read.Identity)) { frame.Reads.Add(item: read); }
    }

    /// <summary>Notes a by-need binding's value taken: by a kept call whose parameter it is, a read its proof asks again
    /// in the new call's body scope; by a frame outside that call, nothing, when the frame saw the value's evaluation
    /// (<see cref="ByNeed"/>), and a read it cannot hold otherwise; and by any other frame, a read it cannot hold.</summary>
    /// <param name="name">The binding's name.</param>
    /// <param name="field">The field the value was taken for.</param>
    /// <param name="position">The position it was lowered at, or <see langword="null"/> for none.</param>
    /// <param name="binding">The by-need binding.</param>
    /// <param name="value">The value taken.</param>
    internal static void ReadByNeed(string name, string? field, object? position, DocumentByNeed binding, DocumentBindingValue value) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if (frame.ArgumentsAt == binding.BoundAt) {
                if (!frame.ArgumentsKeyed) {
                    Add(frame: frame, read: new Found(Field: field, Kind: ((position is null) ? ReadKind.Argument : ReadKind.ArgumentAt), Name: name, Node: value.Node, Position: position, State: DocumentLowering.FieldState, Offset: frame.Offset));
                }
            } else if ((frame.Since >= binding.BoundAt) || !binding.WasSeenBy(frame: frame.Id)) {
                frame.Tainted = true;
            }
        }
    }
    /// <summary>Announces that the next by-need door <paramref name="binding"/> reaches is a binding read that notes its
    /// read itself (<see cref="ReadByNeed"/>).</summary>
    /// <param name="binding">The by-need binding about to be read.</param>
    /// <returns>The binding announced before, to restore when the read returns.</returns>
    internal static DocumentByNeed? Announce(DocumentByNeed binding) {
        var outer = Announced;

        Announced = binding;
        return outer;
    }
    /// <summary>Restores the announcement <see cref="Announce"/> replaced.</summary>
    /// <param name="outer">The announcement to restore.</param>
    internal static void Restore(DocumentByNeed? outer) => Announced = outer;
    /// <summary>Takes the announcement of a binding read of <paramref name="binding"/>, when it is the one announced.</summary>
    /// <param name="binding">The by-need binding whose door is reached.</param>
    /// <returns><see langword="true"/> when a binding read announced this read and notes it itself.</returns>
    internal static bool TakeAnnounced(DocumentByNeed binding) {
        if (!ReferenceEquals(objA: Announced, objB: binding)) { return false; }
        Announced = null;
        return true;
    }
    /// <summary>Judges a read of a by-need value at its door that no binding read announced: a frame that did not see the
    /// value's evaluation, or began inside the call, cannot hold it.</summary>
    /// <param name="binding">The by-need binding read.</param>
    internal static void ReadAtDoor(DocumentByNeed binding) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if ((frame.Since >= binding.BoundAt) || !binding.WasSeenBy(frame: frame.Id)) { frame.Tainted = true; }
        }
    }
    /// <summary>Notes a function's expansion, which a served evaluation must not repeat inside itself.</summary>
    internal static void NoteExpansion(SyntaxNode declaration) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            TrackSet(frame: frame, set: frame.ExpandedNodes, item: declaration, add: true);
        }
    }
    /// <summary>Begins a binding's own evaluation inside whatever is being recorded: the binding is read as a value, so
    /// what it reads and charges is its own, never the reader's.</summary>
    /// <param name="budget">The compilation's budget.</param>
    /// <returns>The scope that ends the binding's evaluation.</returns>
    internal static BindingScope Bind(DocumentEvaluationBudget budget) {
        if (Top is null) { return default; }
        Top = Recorder.Rent(barrier: true, parent: Top, since: 0, work: budget.Work);
        return new BindingScope(budget: budget);
    }
    /// <summary>Begins the evaluation of a by-need binding's value, the one door it is evaluated through: the frames
    /// begun before it was bound see what it reads and charges as their own, and the binding is stamped with them; the
    /// frames begun at or after it (the call that bound it, and everything inside that call) see none of it.</summary>
    /// <param name="budget">The compilation's budget.</param>
    /// <param name="binding">The by-need binding being evaluated.</param>
    /// <returns>The scope that ends the evaluation.</returns>
    internal static BindingScope ByNeed(DocumentEvaluationBudget budget, DocumentByNeed binding) {
        var threshold = binding.BoundAt;
        var seen = (SeenScratch ??= []);

        seen.Clear();
        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            seen.Add(item: frame.Id);
        }
        binding.Stamp(seen: seen);
        if (Top is null) { return default; }
        Top = Recorder.Rent(barrier: true, parent: Top, since: 0, threshold: binding.BoundAt, work: budget.Work);
        return new BindingScope(budget: budget);
    }

    /// <summary>An evaluation begun by <see cref="Bind"/> or <see cref="ByNeed"/>.</summary>
    internal readonly struct BindingScope(DocumentEvaluationBudget? budget) : IDisposable {
        /// <summary>Ends the evaluation: what it charged is excluded from every evaluation it was hidden from.</summary>
        public void Dispose() {
            if ((budget is null) || (Top is not { Barrier: true } barrier)) { return; }
            var spent = (budget.Work - barrier.Work);
            // A frame hidden from inside the barrier but not from outside it is excluded here; one hidden from outside
            // too is excluded by the barrier that hides it, whose own charge holds this one.
            // A call whose key holds its arguments' values proves no read of them, so their evaluation is part of what
            // serving it replays: its work stays the call's.
            var bound = barrier.Threshold;
            var inside = bound;
            var outside = long.MaxValue;

            Top = barrier.Parent;
            Recorder.Return(recorder: barrier);
            for (var frame = Top; ((frame is not null) && (outside != long.MinValue)); frame = frame.Parent) {
                if (frame.Barrier) {
                    inside = Math.Min(val1: inside, val2: frame.Threshold);
                    outside = Math.Min(val1: outside, val2: frame.Threshold);
                    continue;
                }
                if ((frame.Since >= inside) && (frame.Since < outside) && !(frame.ArgumentsKeyed && (frame.ArgumentsAt == bound))) { frame.Excluded += spent; }
            }
        }
    }

    /// <summary>Evaluates a call of a document-level function through the door: served from a kept evaluation that
    /// still stands, or evaluated and kept. A call the door cannot key (a lambda, a function argument, a function
    /// declared inside a template) is evaluated as it stands. The body's evaluation never writes the source map under
    /// the caller's value: the body is not what the caller wrote there.</summary>
    /// <param name="callee">The function.</param>
    /// <param name="arguments">The value of each parameter in order, when every argument is one whose value reading
    /// cannot refuse; otherwise <see langword="null"/>, and the call is kept by the reads its body makes of its
    /// parameters, each argument as written in the <paramref name="call"/> keying it.</param>
    /// <param name="bound">The written argument index for each parameter, or a negative index for its default.</param>
    /// <param name="call">The call as written.</param>
    /// <param name="caller">The scope the call stands in.</param>
    /// <param name="fieldKey">The field the call's value fills.</param>
    /// <param name="body">The call's body scope, each parameter bound there by need, which <paramref name="evaluate"/>
    /// evaluates in.</param>
    /// <param name="boundAt">The serial the parameters were bound at (<see cref="DocumentByNeed.BoundAt"/>).</param>
    /// <param name="evaluate">The call's evaluation: its body inlined in <paramref name="body"/>.</param>
    /// <returns>The call's value, borrowed.</returns>
    internal static DocumentValue? Call(DocumentCallable callee, DocumentValue?[]? arguments, int[] bound, CallExpressionNode call, DocumentScope caller, string? fieldKey, DocumentScope body, long boundAt, Func<DocumentValue?> evaluate) {
        var scope = callee.Scope;
        using var cleared = DocumentLowering.ClearValueLocation(scope: scope);

        if ((scope.Budget.Kept is not { } kept) || callee.Captures || (callee.Builtin is not null) ||
            (callee.Declaration is not FunctionExpressionNode declaration) || !scope.ReadsDocumentConstants) {
            return evaluate();
        }
        // A call of a function already being expanded is the recursion its evaluation refuses.
        if (DocumentLowering.IsExpanding(function: declaration, scope: caller)) {
            return evaluate();
        }
        var position = DocumentLowering.MemberContext(scope: scope);

        if (arguments is not null) {
            return ((DocumentValue?)kept.Through(arguments: arguments, body: body, boundAt: boundAt, calling: caller, declaration: declaration, evaluate: static evaluation => evaluation(), evaluation: evaluate, fieldKey: fieldKey, keyed: true, kind: 'F', position: position, scope: scope).Value);
        }
        // Each argument as written keys the call, since a body may read a parameter's source as well as its value (an
        // operand inlines it); its value is a read the proof asks again in the new call's body scope. Where it was
        // written keys it too: a default's names resolve in the call's own invocation (another parameter), an argument's
        // where the call stands, and following a callable through either reads no value the proof asks again.
        return ((DocumentValue?)kept.Through(arguments: [], body: body, boundAt: boundAt, calling: caller, declaration: declaration, evaluate: static evaluation => evaluation(), evaluation: evaluate, fieldKey: fieldKey, keyed: false, kind: 'A', position: position, scope: scope,
            spelling: new CallSpelling(Call: call, Parameters: callee.Parameters, Bound: bound)).Value);
    }
    /// <summary>Evaluates a document-level binding's value through the door, at no position or at
    /// <paramref name="position"/>: served from a kept evaluation that still stands, or evaluated and kept. A binding
    /// the door cannot key (one a template binds, one lowered at a value the caller is mapping) is evaluated as it
    /// stands.</summary>
    /// <param name="expression">The binding's expression.</param>
    /// <param name="lexical">The scope it evaluates in.</param>
    /// <param name="fieldKey">The field it is evaluated for.</param>
    /// <param name="position">The position it lowers at, or <see langword="null"/> for none.</param>
    /// <param name="positioned">Whether the binding's value lowers where it lands.</param>
    /// <returns>The binding's value, borrowed.</returns>
    internal static DocumentValue? Binding(ExpressionNode expression, DocumentScope lexical, string? fieldKey, object? position, bool positioned) {
        var evaluation = (Expression: expression, Scope: lexical, Field: fieldKey, Position: position, Positioned: positioned);
        // A bound expression (a by-need argument, a vocabulary's argument) is evaluated where it was written, in a context
        // its text does not spell, so it is evaluated as it stands.
        if ((expression is DocumentBoundExpression) || (lexical.Budget.Kept is not { } kept) || !lexical.ReadsDocumentConstants || !lexical.Locals.IsEmpty || DocumentLowering.HasValueLocation(scope: lexical)) {
            return Evaluate(evaluation: evaluation);
        }
        return ((DocumentValue?)kept.Through(arguments: [], body: null, boundAt: long.MinValue, calling: lexical, declaration: expression, evaluate: Evaluate, evaluation: evaluation, fieldKey: fieldKey, keyed: false, kind: ((position is null) ? 'L' : 'P'), position: position, scope: lexical).Value);

        static DocumentValue? Evaluate((ExpressionNode Expression, DocumentScope Scope, string? Field, object? Position, bool Positioned) evaluation) =>
            (evaluation.Positioned
                ? DocumentLowering.At(context: evaluation.Position, state: evaluation, scope: evaluation.Scope,
                    lower: static evaluation => DocumentLowering.PlaceValue(expr: evaluation.Expression, fieldKey: evaluation.Field, scope: evaluation.Scope))
                : DocumentLowering.EvaluateAtNoPosition(expr: evaluation.Expression, fieldKey: evaluation.Field, scope: evaluation.Scope));
    }
    // A child owns its reads, including its argument binding. The parent can ask for it again only at a
    // position it can reconstruct from its invocation. Other positions still use the child's own record.
    internal static ExpansionStamp? ExpandChild(CallExpressionNode call, DocumentScope calling, JsonObject landing,
        ReplayExpansion replay, bool proving, Func<bool, ExpansionStamp?> expand) {
        if (proving) {
            using var isolation = Bind(budget: calling.Budget);

            return expand(true);
        }
        var threshold = long.MaxValue;
        var parent = Visible(frame: Top, threshold: ref threshold);

        if ((parent is null) || !ReferenceEquals(objA: parent.Scope, objB: calling) ||
            !ReferenceEquals(objA: parent.Overlay, objB: landing) ||
            (parent.Pointer != calling.CurrentPointer) ||
            (parent.Depth != calling.Budget.Depth) ||
            (Visible(frame: parent.Parent, threshold: ref threshold) is not null)) { return expand(false); }

        // A child with no reusable record runs inline for its parent. When the child can be replayed, replace
        // those observations with the single child read.
        var before = calling.Budget.Work;
        var mark = parent.Mark();
        var stamp = expand(true);

        if (stamp is { } result) {
            var prefix = (result.ReadsOutput ? KeepValue(scope: calling, value: landing, captureOrigins: true) : null);

            if (result.ReadsOutput && (prefix is null)) { return stamp; }

            mark.Restore();
            parent.Excluded += (calling.Budget.Work - before);
            parent.Reads.Add(item: new Found(Kind: ReadKind.Expansion, Name: string.Empty, Field: null, Position: new ChildExpansion(Call: call, Replay: replay, Stamp: result, Prefix: prefix, Weight: (96L + (prefix?.Weight ?? 0L))), State: DocumentLowering.FieldState, Node: null));
            parent.ForgetFacts();
        }
        return stamp;
    }
    // The door: a record of this evaluation that still stands is served; otherwise the evaluation runs, recorded, and is
    // kept. `scope` is where the declaration's names resolve (the document's constants), `calling` where the call stands
    // (its expansions), and `body` a call's body scope, where its reads of its own parameters (bound at `boundAt`) are
    // proved; a call's record begins at `boundAt`, so its parameters are bindings it made.
    internal (JsonObject Value, ExpansionStamp? Stamp) Expand(DocumentLowering.TemplateInvocation invocation, CallExpressionNode call, DocumentScope calling, JsonObject overlay, SourceMap.IsolatedEntries? entries, string context, Func<JsonNode?> evaluate, bool proving, ReplayExpansion replay, bool stamping) {
        var scope = invocation.Scope;
        var origin = scope.SourceMap?.CaptureOrigin(span: call.Span);

        if (Digests.Of(node: call) is not { } site) { return ((proving ? overlay : (JsonObject)evaluate()!), null); }
        var position = DocumentLowering.MemberContext(scope: scope);
        string?[] inputs = [
            site.ToString(format: "x32", provider: CultureInfo.InvariantCulture),
            calling.SourcePath,
            calling.BasePath,
            calling.CurrentPointer,
            origin?.SourcePath,
            origin?.ModuleInstancePath,
            context,
            ((entries is null) ? null : "source map"),
        ];

        var (value, record, digest, height) = Through(kind: 'T', declaration: invocation.Template, scope: scope, body: scope, definition: invocation.Definition,
            boundAt: invocation.BoundAt, keyed: false, calling: calling, fieldKey: null, position: position,
            arguments: [], evaluate: static evaluation => evaluation(), evaluation: evaluate, overlay: overlay, entries: entries, inputs: inputs, materialize: !proving, replay: replay);
        return ((((JsonObject?)value) ?? overlay), ((stamping && (record is not null))
            ? new ExpansionStamp(Key: digest, Result: record.ResultDigest, Height: (height.Evaluation, height.Expansion, height.Bindings), Position: position, ReadsOutput: record.ReadsOutput)
            : null));
    }

    /// <summary>Returns a declaration's reusable identity, including its source, or null when it carries a live binding.</summary>
    public static UInt128? SyntaxDigest(SyntaxNode declaration) => Digests.Of(node: declaration);

    private (object? Value, Kept? Record, UInt128 Digest, DocumentDepth Height) Through<T>(char kind, SyntaxNode declaration, DocumentScope scope, DocumentScope? body, long boundAt, bool keyed, DocumentScope calling, string? fieldKey, object? position, DocumentValue?[] arguments, Func<T, object?> evaluate, T evaluation, JsonObject? overlay = null, SourceMap.IsolatedEntries? entries = null, string?[]? inputs = null, DocumentScope? definition = null, CallSpelling? spelling = null, bool materialize = true, ReplayExpansion? replay = null) {
        var budget = scope.Budget;

        definition ??= scope;

        if (scope.Diagnostics.HasErrors || (Digests.Of(node: declaration) is not { } declared)) {
            return EvaluateUnkept();
        }
        // A declaration not kept lately is evaluated as it stands, and recorded again now and then in case its later
        // calls are kept.
        if ((overlay is null) && BackOff(declared: declared)) { return EvaluateUnkept(); }
        if (KeyOf(arguments: arguments, budget: budget, declared: declared, fieldKey: fieldKey, inputs: inputs, kind: kind, position: position, scope: scope, spelling: spelling) is not { } key) {
            return EvaluateUnkept();
        }

        if (!m_kept.TryGetValue(key: key, value: out var variants) && (budget.KeptPersistence is { HasCandidates: true }) &&
            (OnDisk(budget: budget, key: key) is { } disk)) {
            variants = ReadRecords(declaration: declaration, disk: disk, replay: replay);
            if (variants is not null) { m_kept.Set(key: key, value: variants); }
        }
        if (variants is not null) {
            foreach (var variant in variants) {
                // A fresh by-need invocation has no argument memo. Repeated probes in the compile that recorded it
                // would evaluate the arguments speculatively and often discard that work again.
                if ((variant.ArgumentTrial != 0) && (variant.ArgumentTrial == budget.Serial)) { continue; }
                if (Stands(body: body, budget: budget, calling: calling, kept: variant, scope: scope, definition: definition, overlay: overlay, height: out var height)) {
                    if (variant.DiskUse is not null) {
                        Interlocked.Exchange(location1: ref variant.DiskUse, value: null)?.Invoke();
                    }
                    if (m_missed.ContainsKey(key: key.Digest)) { _ = m_missed.TryRemove(key: key.Digest, value: out _); }
                    return (Serve(declaration: (((declaration is ExpressionNode) && (body is not null)) ? declaration : null), height: height, kept: variant, materialize: materialize, scope: scope), variant, key.Digest, height);
                }
            }
            budget.CountKeptMiss();
            if ((variants[0].ArgumentTrial != 0) && (variants[0].ArgumentTrial == budget.Serial)) { return EvaluateUnkept(); }
            // A key whose every variant fails again and again (a call in a loop, keyed by an argument as written whose
            // value each iteration changes) would record a variant only to evict it unserved; past the limit it is
            // evaluated as it stands, and recorded again now and then in case its calls settle.
            if (variants.Length >= MostVariants) {
                var missed = m_missed.AddOrUpdate(key: key.Digest, addValue: 1, updateValueFactory: static (_, run) => (run + 1));

                if ((missed > MissedLimit) && ((missed % (UnkeptLimit * 64)) != 0)) {
                    return EvaluateUnkept();
                }
            }
        } else if (budget.KeptPersistence is not null) { budget.CountKeptMiss(); }
        var unkeptKey = ((overlay is null) ? declared : key.Digest);

        if ((overlay is not null) && BackOff(declared: unkeptKey)) { return EvaluateUnkept(); }
        var (value, record) = Record(argumentsAt: ((body is not null) ? boundAt : long.MinValue), budget: budget, unkeptKey: unkeptKey, evaluate: evaluate, evaluation: evaluation, key: key, keyed: keyed, scope: scope, definition: definition, variants: variants, overlay: overlay, entries: entries?.Entries);
        if ((record is not null) && (OnDisk(budget: budget, key: key) is { } persist)) {
            Publish(declaration: declaration, disk: persist, record: record);
        }
        return (value, record, key.Digest, (record?.Height ?? default));

        (object?, Kept?, UInt128, DocumentDepth) EvaluateUnkept() => ((materialize ? evaluate(evaluation) : null), null, default, default);
    }
    private bool BackOff(UInt128 declared) {
        if (!m_unkept.TryGetValue(key: declared, value: out var unkept) || (unkept < UnkeptLimit)) { return false; }
        m_unkept[declared] = (((unkept + 1) >= (UnkeptLimit * 64)) ? 0 : (unkept + 1));
        return true;
    }

    // One hasher a thread reuses for keys and one for values, so keying a call allocates none.
    [ThreadStatic]
    private static XxHash128? KeyHasher;
    [ThreadStatic]
    private static XxHash128? ValueHasher;

    private static XxHash128 Fresh(ref XxHash128? held) {
        var hash = (held ??= new XxHash128());

        hash.Reset();
        return hash;
    }
    private static Key? KeyOf(char kind, UInt128 declared, DocumentScope scope, DocumentEvaluationBudget budget, string? fieldKey, object? position, DocumentValue?[] arguments, string?[]? inputs, CallSpelling? spelling) {
        var hash = Fresh(held: ref KeyHasher);

        AppendKind(hash: hash, kind: kind);
        AppendDigest(digest: declared, hash: hash);
        AppendText(hash: hash, text: fieldKey);
        AppendKind(hash: hash, kind: (DocumentLowering.EntersOwnField(fieldKey: fieldKey) ? '=' : '~'));
        var destination = DocumentDimensions.DestinationOf(fieldKey: fieldKey, scope: scope);

        AppendKind(hash: hash, kind: (destination.HasValue ? 'D' : 'N'));
        if (destination is { } unit) {
            var dimension = unit.Dimension;

            AppendKind(hash: hash, kind: (unit.AdmitsUnits ? 'U' : 'R'));
            AppendKind(hash: hash, kind: (unit.Degrees ? 'D' : 'C'));
            hash.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<PhysicalDimension>(reference: in dimension)));
        }
        AppendText(hash: hash, text: scope.BasePath);
        foreach (var argument in arguments) {
            AppendValue(budget: budget, hash: hash, node: argument);
        }
        if (spelling is { } written) {
            for (var index = 0; (index < written.Bound.Length); index++) {
                var argument = written.Bound[index];
                var expression = ((argument < 0) ? written.Parameters[index].DefaultValue! : written.Call.Arguments[argument].Value);

                if (Digests.Of(node: expression) is not { } digest) { return null; }
                AppendKind(hash: hash, kind: ((argument < 0) ? 'd' : 'a'));
                AppendDigest(digest: digest, hash: hash);
            }
        }
        if (inputs is not null) {
            foreach (var input in inputs) { AppendText(hash: hash, text: input); }
            for (var origin = scope.OriginRelated; (origin is not null); origin = origin.Next) {
                AppendText(hash: hash, text: origin.Message);
                AppendText(hash: hash, text: origin.SourcePath);
                AppendSpan(hash: hash, span: origin.Span);
            }
        }
        return new Key(Digest: hash.GetCurrentHashAsUInt128(), Position: position, Vocabulary: scope.Vocabulary);
    }
    // Whether a record still stands where it is asked for now: no declaration it expanded is being expanded (serving it
    // would hide a recursion), the budget has room for what it charged, and each read it made, made again in order,
    // finds what it found. A read that differs stops the proof, so the proof reads only what the evaluation would. A
    // call's reads of its own parameters are asked in its body scope (`body`), where the new call's arguments are bound
    // by need: a proof that reads one evaluates the argument as the body would, once for the proof and the call.
    private static bool Stands(Kept kept, DocumentScope scope, DocumentScope definition, DocumentScope? body, DocumentScope calling, DocumentEvaluationBudget budget, JsonObject? overlay, out DocumentDepth height) {
        height = kept.Height;
        if (!budget.HasRoomFor(work: kept.Work, height: height)) {
            return false;
        }
        if (kept.Expanded.Length > 0) {
            foreach (var node in DocumentLowering.ExpandingFunctions(scope: calling)) {
                if ((Digests.Of(node: node) is { } expanding) && (Array.IndexOf(array: kept.Expanded, value: expanding) >= 0)) {
                    return false;
                }
            }
        }
        // No observable state may survive a failed proof. Successful binding reads leave their memo and spend in
        // place, and successful journal writes become the expansion's writes.
        var checkpoint = budget.ProofCheckpoint();
        var undo = (ProofUndo ??= []);
        var frames = (ProofFrames ??= []);
        var marked = frames.Count;
        var start = undo.Count;
        var stands = false;
        var since = ProofSince;

        for (var frame = Top; (frame is not null); frame = frame.Parent) {
            if (!frame.Barrier) {
                frames.Add(item: frame.Mark());
            }
        }
        ProofDepth++;
        ProofSince = DocumentBindingSerials.Peek();
        try {
            using var measured = budget.MeasureHeight();

            if (!ProveReads(body: body, budget: budget, definition: definition, kept: kept, overlay: overlay, scope: scope)) { return false; }
            height = DocumentDepth.Max(left: height, right: measured.Height);
            stands = budget.HasRoomFor(work: kept.Work, height: height);
            return stands;
        } catch (Exception error) when ((error is DocumentEvaluationException or Unproven)) {
            return false;
        } finally {
            if (!stands) {
                for (var index = (undo.Count - 1); (index >= start); index--) { undo[index].Undo(); }
                undo.RemoveRange(index: start, count: (undo.Count - start));
                budget.RestoreProof(checkpoint: checkpoint);
                for (var index = marked; (index < frames.Count); index++) { frames[index].Restore(); }
            }
            ProofSince = since;
            frames.RemoveRange(index: marked, count: (frames.Count - marked));
            if (--ProofDepth == 0) { undo.Clear(); }
        }
    }
    private static bool ProveReads(Kept kept, DocumentScope scope, DocumentScope definition, DocumentScope? body, DocumentEvaluationBudget budget, JsonObject? overlay) {
        foreach (var read in kept.Reads) {
            using var offset = budget.AtOffset(offset: read.Offset);

            switch (read.Kind) {
                case ReadKind.Declaration:
                    if (!definition.Constants.TryGetValue(key: read.Name, value: out var bound) || (Digests.Of(node: bound) != read.Digest)) {
                        return false;
                    }
                    break;
                case ReadKind.Absent:
                    if (definition.Constants.TryGetValue(key: read.Name, value: out _)) {
                        return false;
                    }
                    break;
                case ReadKind.Template:
                    if ((scope.TryTemplate(name: read.Name, template: out var template) ? Digests.Of(node: template) : UInt128.Zero) != read.Digest) {
                        return false;
                    }
                    break;
                case ReadKind.Dimension or ReadKind.ArgumentDimension:
                    var dimensions = ((read.Kind == ReadKind.Dimension) ? definition : body);
                    if ((dimensions is null) || (DocumentDimensions.Identifier(name: read.Name, scope: dimensions) != ((InferredDimension)read.Position!))) {
                        return false;
                    }
                    break;
                case ReadKind.Fact:
                    var fact = ((IDocumentFact)read.Position!);
                    if (fact.Ask(overlay: overlay, scope: scope) != read.Digest) {
                        return false;
                    }
                    fact.NoteProved(scope: scope);
                    break;
                case ReadKind.Write:
                    if (!((DocumentCatalog.IWrite)read.Position!).TryApply(scope: scope)) { return false; }
                    break;
                case ReadKind.Value or ReadKind.Argument or ReadKind.ValueAt or ReadKind.ArgumentAt:
                    if (!ProveBinding(body: body, budget: budget, read: read, scope: definition)) { return false; }
                    break;
                case ReadKind.Program:
                    if (!ProveProgram(read: read, scope: definition)) { return false; }
                    break;
                case ReadKind.Expansion: {
                        var child = ((ChildExpansion)read.Position!);
                        using var state = DocumentLowering.InFieldState(state: read.State);
                        var prefix = ((JsonObject?)child.Prefix?.Materialize(scope: scope));

                        if ((child.Replay(child.Call, overlay!, scope, prefix) is not { } current) ||
                            (current.Key != child.Stamp.Key) || (current.Result != child.Stamp.Result) || !Equals(objA: current.Position, objB: child.Stamp.Position) ||
                            (current.ReadsOutput && !child.Stamp.ReadsOutput)) { return false; }
                        break;
                    }
            }
        }
        budget.CancellationToken.ThrowIfCancellationRequested();
        return true;
    }
    // A served record charges what its evaluation charged, tells every evaluation it stands inside what it expanded (a
    // served call, the function itself too), and answers a copy of its value carrying the records the value carried.
    private static object? Serve(Kept kept, DocumentScope scope, SyntaxNode? declaration, DocumentDepth height, bool materialize) {
        var budget = scope.Budget;
        var threshold = long.MaxValue;

        budget.Replay(work: kept.Work, height: height);
        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            NoteExpanded(frame: frame, digests: kept.Expanded);
            if (declaration is not null) { TrackSet(frame: frame, set: frame.ExpandedNodes, item: declaration, add: true); }
        }
        if (!materialize) { return null; }
        var value = kept.Value.Materialize(scope: scope);

        foreach (var (pointer, origin) in kept.Entries) {
            scope.SourceMap!.Register(jsonPointer: pointer, origin: origin);
        }
        return value;
    }
    private (object? Value, Kept? Record) Record<T>(Key key, UInt128 unkeptKey, DocumentScope scope, DocumentScope definition, DocumentEvaluationBudget budget, Kept[]? variants, long argumentsAt, bool keyed, Func<T, object?> evaluate, T evaluation, JsonObject? overlay, IReadOnlyDictionary<string, SourceOrigin>? entries) {
        // Every frame made from here on (its lambdas' and loops' locals) is the evaluation's own, and a call's from where
        // its parameters were bound. The clock advances, so a binding made after this record began is never mistaken
        // for one made before it.
        var since = ((argumentsAt != long.MinValue) ? argumentsAt : DocumentBindingSerials.Next());
        var frame = Recorder.Rent(scope: scope, declaration: definition, argumentsAt: argumentsAt, argumentsKeyed: keyed, barrier: false, parent: Top, since: since, work: budget.Work,
            overlay: overlay, entries: entries, position: key.Position);
        using var depths = budget.MeasureHeight();

        frame.Depth = budget.Depth;
        object? value = null;
        var finished = false;

        Top = frame;
        // Every file a read through CompileInputs learns while the evaluation runs is one of its facts (InputFact),
        // whichever reader made the read.
        var observing = CompileInputs.Observe(observer: InputObserver.Instance);
        // A failure is cleaned up in a finally, never caught and thrown again: each rethrow nests a dispatch of its own
        // on the stack, so a chain of recorded bindings failing deep down would overflow the stack it unwinds.
        try {
            value = evaluate(evaluation);
            finished = true;
        } finally {
            observing.Dispose();
            if (!finished) {
                Top = frame.Parent;
                Recorder.Return(recorder: frame);
                // An evaluation that failed inside one being recorded leaves that one's record without what followed.
                Taint();
            }
        }
        Top = frame.Parent;
        var height = depths.Height;
        var work = ((budget.Work - frame.Work) - frame.Excluded);

        var threshold = long.MaxValue;

        for (var outer = Visible(frame: Top, threshold: ref threshold); (outer is not null); outer = Visible(frame: outer.Parent, threshold: ref threshold)) {
            NoteExpanded(frame: outer, digests: frame.ExpandedDigests);
        }
        var kept = ((frame.Tainted || ((work < MinimumWork) && (overlay is null)))
            ? null
            : Keep(budget: budget, frame: frame, height: height, scope: scope, value: value, work: work));

        Recorder.Return(recorder: frame);
        if (kept is null) {
            _ = m_unkept.AddOrUpdate(addValue: 1, key: unkeptKey, updateValueFactory: static (_, run) => (run + 1));
            return (value, null);
        }
        if (overlay is not null) { kept.ResultDigest = ExpansionDigest(kept: kept); }
        if (m_unkept.ContainsKey(key: unkeptKey)) { _ = m_unkept.TryRemove(key: unkeptKey, value: out _); }
        var previous = Math.Min(val1: (variants?.Length ?? 0), val2: (MostVariants - 1));
        var next = new Kept[(previous + 1)];

        next[0] = kept;
        variants.AsSpan(length: previous, start: 0).CopyTo(destination: next.AsSpan(start: 1));
        m_kept.Set(key: key, value: next);
        budget.CountKept();
        return (value, kept);
    }
    // The record of a finished evaluation: its reads as digests, what it expanded, and a copy of its value with the
    // records the value's nodes carry. Null when a read cannot be spelled as a digest.
    private static Kept? Keep(DocumentScope scope, DocumentEvaluationBudget budget, Recorder frame, object? value, int work, DocumentDepth height) {
        var reads = new Read[frame.Reads.Count];
        var argumentTrial = 0L;

        for (var index = 0; (index < reads.Length); index++) {
            var found = frame.Reads[index];
            var position = found.Position;
            UInt128 digest;

            switch (found.Kind) {
                case ReadKind.Declaration:
                    if ((found.Node is not ExpressionNode bound) || (Digests.Of(node: bound) is not { } printed)) { return null; }
                    digest = printed;
                    break;
                case ReadKind.Absent:
                case ReadKind.Write:
                case ReadKind.Expansion:
                    digest = default;
                    break;
                case ReadKind.Template:
                    if ((found.Node is TemplateNode template) && (Digests.Of(node: template) is not { })) { return null; }
                    digest = ((found.Node is TemplateNode held) ? Digests.Of(node: held)!.Value : UInt128.Zero);
                    break;
                case ReadKind.Dimension or ReadKind.ArgumentDimension:
                    position = found.Node;
                    digest = default;
                    break;
                case ReadKind.Fact or ReadKind.Program:
                    digest = ((UInt128)found.Node!);
                    break;
                default:
                    var node = ((DocumentValue?)found.Node);
                    if (position is Selection selection) {
                        position = MemberPath.From(root: node, selection: selection);
                        if (position is not null) { node = selection.Result; }
                    }
                    digest = ValueDigest(budget: budget, node: node);
                    break;
            }
            if (!Proving && (found.Kind is ReadKind.Argument or ReadKind.ArgumentAt or ReadKind.ArgumentDimension)) { argumentTrial = budget.Serial; }
            reads[index] = new Read(Digest: digest, Field: found.Field, Kind: found.Kind, Name: found.Name, Position: position, State: found.State, Offset: found.Offset);
        }
        var expanded = frame.ExpandedDigests;

        foreach (var node in frame.ExpandedNodes) {
            if (Digests.Of(node: node) is not { } digest) { return null; }
            expanded.Add(item: digest);
        }
        if (KeepValue(scope: scope, value: value, captureOrigins: (frame.Overlay is not null), frame: frame) is not { } encoded) { return null; }
        var weight = (((160L + encoded.Weight) + (80L * reads.Length)) + (16L * expanded.Count));

        foreach (var read in reads) {
            weight += (2L * read.Name.Length);
            if (read.Position is DocumentCatalog.IWrite write) { weight += write.Weight; }
            if (read.Position is ChildExpansion child) { weight += child.Weight; }
            if (read.Position is MemberPath path) { weight += (32 + (16 * path.Steps.Length)); }
            if (read.Position is string written) { weight += (2L * written.Length); }
        }
        if (frame.Entries is not null) {
            foreach (var (pointer, _) in frame.Entries) { weight += (160L + (2L * pointer.Length)); }
        }
        return new Kept(
            argumentTrial: argumentTrial,
            expanded: [.. expanded],
            entries: ((frame.Entries is null) ? [] : [.. frame.Entries]),
            height: height,
            reads: reads,
            value: encoded,
            weight: weight,
            work: work
        );

    }
    private static UInt128 ExpansionDigest(Kept kept) {
        var hash = Fresh(held: ref ValueHasher);

        kept.Value.Encoding.AppendTo(hash: hash);
        AppendCount(count: kept.Value.Marks.Length, hash: hash);
        foreach (var mark in kept.Value.Marks) {
            AppendCount(count: mark.Index, hash: hash);
            AppendText(text: mark.WrittenBeside, hash: hash);
            AppendCount(count: (mark.Origins?.Length ?? -1), hash: hash);
            foreach (var (key, (path, span)) in (mark.Origins ?? [])) {
                AppendText(hash: hash, text: key);
                AppendText(hash: hash, text: path);
                AppendSpan(hash: hash, span: span);
            }
        }
        foreach (var (pointer, origin) in kept.Entries) {
            AppendText(hash: hash, text: pointer);
            AppendText(text: origin.SourcePath, hash: hash);
            AppendText(text: origin.ModuleInstancePath, hash: hash);
            AppendSpan(span: origin.Span, hash: hash);
            AppendKind(kind: (origin.DefinesNode ? 'D' : 'V'), hash: hash);
            AppendCount(count: ((int)origin.ValueForm), hash: hash);
            AppendKind(kind: (origin.ValueSpan.HasValue ? 'S' : '-'), hash: hash);
            if (origin.ValueSpan is { } span) { AppendSpan(hash: hash, span: span); }
        }
        return hash.GetCurrentHashAsUInt128();
    }
    // A value's digest within one compilation, held by its node: what a binding found, proved against what it found
    // when it was recorded.
    private static UInt128 ValueDigest(DocumentEvaluationBudget budget, DocumentValue? node) {
        if (node is null) { return default; }
        var held = budget.KeptDigests;

        if (!held.TryGetValue(key: node, value: out var digest)) {
            var hash = Fresh(held: ref ValueHasher);

            AppendValue(budget: budget, hash: hash, node: node);
            held[node] = digest = hash.GetCurrentHashAsUInt128();
        }
        return digest;
    }

    // A value this large stands in its holder's digest by its own, computed once however often it is shared, so a
    // value built by sharing another is digested in the work its distinct parts cost rather than its expansion's.
    private const long SharedDigestWork = 256L;

    // The digest of a value too large to stream into its holder's, held as ValueDigest holds every digest.
    private static UInt128 SharedDigest(DocumentEvaluationBudget budget, DocumentValue node) {
        var held = budget.KeptDigests;

        if (!held.TryGetValue(key: node, value: out var digest)) {
            var hash = new XxHash128();

            AppendValue(budget: budget, hash: hash, node: node);
            held[node] = digest = hash.GetCurrentHashAsUInt128();
        }
        return digest;
    }
    private static void AppendElement(XxHash128 hash, DocumentValue? element, DocumentEvaluationBudget budget) {
        if ((element is not null) && (element.Work > SharedDigestWork)) {
            Span<byte> tag = stackalloc byte[1];

            tag[0] = 5;
            hash.Append(source: tag);
            AppendDigest(digest: SharedDigest(budget: budget, node: element), hash: hash);
            return;
        }
        AppendValue(budget: budget, hash: hash, node: element);
    }
    // A value exactly: its structure, each object's members in order, each scalar's kind and value as it is held, and
    // the record its nodes carry (the directory a string was written beside).
    private static void AppendValue(XxHash128 hash, DocumentValue? node, DocumentEvaluationBudget budget) {
        Span<byte> tag = stackalloc byte[1];

        switch (node) {
            case null:
                tag[0] = 0;
                hash.Append(source: tag);
                return;
            case DocumentArray array:
                tag[0] = 1;
                hash.Append(source: tag);
                AppendCount(count: array.Count, hash: hash);
                foreach (var element in array.Items) { AppendElement(budget: budget, element: element, hash: hash); }
                break;
            case DocumentObject obj:
                tag[0] = 2;
                hash.Append(source: tag);
                AppendCount(count: obj.Count, hash: hash);
                foreach (var (name, member) in obj.Members) {
                    AppendText(hash: hash, text: name);
                    AppendElement(budget: budget, element: member, hash: hash);
                }
                break;
            case DocumentPrimitive scalar:
                // A refusal's placeholder (DocumentLowering.IsRefusedRead) is no value: a read that found one finds
                // something else than the value it stands in for, which its consumers propagate rather than read.
                tag[0] = ((byte)(DocumentLowering.IsRefusedRead(value: scalar) ? 4 : 3));
                hash.Append(source: tag);
                AppendScalar(hash: hash, scalar: scalar);
                if (budget.TryGetWrittenBeside(directory: out var directory, value: scalar)) {
                    AppendText(hash: hash, text: directory);
                }
                break;
        }
    }
    private static void AppendScalar(XxHash128 hash, DocumentPrimitive scalar) {
        // The common kinds are read as the type they were made with, so hashing one boxes nothing.
        switch (scalar.Held) {
            case TypeCode.String when scalar.TryGetValue<string>(value: out var text):
                AppendText(hash: hash, text: typeof(string).FullName);
                AppendText(hash: hash, text: text);
                return;
            case TypeCode.Int64 when scalar.TryGetValue<long>(value: out var integer):
                AppendText(hash: hash, text: typeof(long).FullName);
                hash.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<long>(reference: in integer)));
                return;
            case TypeCode.Double when scalar.TryGetValue<double>(value: out var real):
                AppendText(hash: hash, text: typeof(double).FullName);
                hash.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<double>(reference: in real)));
                return;
            case TypeCode.Boolean when scalar.TryGetValue<bool>(value: out var flag):
                AppendText(hash: hash, text: typeof(bool).FullName);
                AppendText(hash: hash, text: (flag ? "1" : "0"));
                return;
        }
        if (scalar.TryGetValue<JsonElement>(value: out var element)) {
            AppendText(hash: hash, text: "E");
            AppendText(hash: hash, text: element.GetRawText());
            return;
        }
        var held = scalar.GetValue<object>();

        AppendText(hash: hash, text: held.GetType().FullName);
        switch (held) {
            case long integer:
                hash.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<long>(reference: in integer)));
                break;
            case double real:
                hash.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<double>(reference: in real)));
                break;
            case decimal exact:
                Span<int> bits = stackalloc int[4];

                _ = decimal.GetBits(d: exact, destination: bits);
                hash.Append(source: MemoryMarshal.AsBytes(span: bits));
                break;
            case string text:
                AppendText(hash: hash, text: text);
                break;
            case bool flag:
                AppendText(hash: hash, text: (flag ? "1" : "0"));
                break;
            default:
                AppendText(hash: hash, text: Convert.ToString(value: held, provider: CultureInfo.InvariantCulture));
                break;
        }
    }
    private static void AppendKind(XxHash128 hash, char kind) => hash.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<char>(reference: in kind)));
    private static void AppendCount(XxHash128 hash, int count) => hash.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<int>(reference: in count)));
    private static void AppendDigest(XxHash128 hash, UInt128 digest) => hash.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<UInt128>(reference: in digest)));

    // Each declaration's digest, held by its node: its printed form (PuckPrinter, whose output compiles as the
    // declaration does, wherever it stands in its file), the file that declared it, and whether a read of its value is
    // refused. A library's declarations are parsed once for every compile that imports it, so its digests are too.
    private static class Digests {
        private static readonly Puck.Abstractions.CodeDerivedTable<SyntaxNode, Digest> Held = new();

        [ThreadStatic]
        private static XxHash128? Hasher;

        private sealed class Digest(UInt128? value) {
            public UInt128? Value { get; } = value;
        }

        public static UInt128? Of(SyntaxNode node) => Held.GetValue(key: node, derive: static node => new Digest(value: Print(node: node))).Value;

        private static UInt128? Print(SyntaxNode node) {
            var text = new StringBuilder();

            try {
                switch (node) {
                    case TemplateNode template:
                        if (PuckPrinter.TryPrint(document: new DocumentNode(Schema: null, Statements: [template])) is not { } printed) { return null; }
                        text.Append(value: printed).Append(value: '\0').Append(value: template.DefinitionPath);
                        break;
                    case FunctionExpressionNode function:
                        text.Append(value: "function(");
                        foreach (var parameter in function.Parameters) {
                            // A parameter's kind and unit convert its argument where it is bound, so they are part of
                            // what the function is.
                            text.Append(value: parameter.Name).Append(value: ':').Append(value: parameter.Kind).Append(value: ':').Append(value: parameter.Unit).Append(value: '=');
                            if (parameter.DefaultValue is { } fallback) { text.Append(value: PuckPrinter.PrintExpression(expression: fallback)); }
                            text.Append(value: ',');
                        }
                        text.Append(value: ")=").Append(value: PuckPrinter.PrintExpression(expression: function.Body));
                        break;
                    case DocumentBoundExpression:
                        return null;
                    case ExpressionNode expression:
                        text.Append(value: PuckPrinter.PrintExpression(expression: expression));
                        break;
                    default:
                        return null;
                }
            } catch (Exception exception) when ((exception is InvalidOperationException or NotSupportedException or ArgumentException)) {
                return null;
            }
            if (node is ExpressionNode declared) {
                text.Append(value: '\0').Append(value: DocumentScope.DefinitionPathOf(value: declared));
                if (DocumentScope.IsRefusedBinding(expression: declared)) { text.Append(value: "\0refused"); }
            }
            var hash = Fresh(held: ref Hasher);

            AppendText(hash: hash, text: text.ToString());
            if (node is TemplateNode or CallExpressionNode) { AppendSpans(hash: hash, node: node); }
            return hash.GetCurrentHashAsUInt128();
        }
    }

    private static void AppendSpans(XxHash128 hash, SyntaxNode node) {
        AppendSpan(hash: hash, span: node.Span);
        var children = node.Children();

        AppendCount(count: children.Count, hash: hash);
        foreach (var child in children) { AppendSpans(hash: hash, node: child); }
    }
    private static void AppendSpan(XxHash128 hash, SourceSpan span) {
        AppendCount(count: span.Offset, hash: hash);
        AppendCount(count: span.Length, hash: hash);
        AppendCount(count: span.Line, hash: hash);
        AppendCount(count: span.Column, hash: hash);
    }
}
