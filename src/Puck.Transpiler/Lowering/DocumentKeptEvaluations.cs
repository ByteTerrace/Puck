using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Assets;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Formatting;
using Puck.Transpiler.Units;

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

/// <summary>A question about a compilation's state outside its bindings (a catalog the vocabulary keeps in a scope's
/// annotations) whose answer an evaluation depends on, which a kept evaluation's proof asks again
/// (<see cref="DocumentKeptEvaluations.NoteFact"/>).</summary>
/// <remarks>Two facts that are equal ask the same question. A fact holds nothing of the compilation that asked it, since
/// a record outlives its compilation.</remarks>
public interface IDocumentFact {
    /// <summary>Returns the answer to the question in <paramref name="scope"/>, as a digest that is equal exactly when the
    /// answer is.</summary>
    /// <param name="scope">The scope the question is asked in; its annotations hold what is asked about.</param>
    /// <returns>The answer's digest.</returns>
    UInt128 Ask(DocumentScope scope);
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
    // The frames that saw every evaluation of the value so far, or null before its first.
    private long[]? m_seenBy;

    /// <summary>Gets the serial the binding took when it was bound: a frame begun at or after it is inside the call.</summary>
    public long BoundAt { get; } = boundAt;
    /// <summary>Gets the binding's values as its reads took them, by field and destination, whichever scope read them
    /// (<see cref="DocumentScope.TryEvaluateBinding(string, string?, out JsonNode?)"/>).</summary>
    public Dictionary<(Puck.Abstractions.Collections.ByReference<ExpressionNode> Expression, string? Field, FieldUnit? Destination), JsonNode?> Values => (field ??= []);

    /// <summary>Stamps one evaluation of the value with the frames that saw it, keeping only the frames that saw every
    /// evaluation.</summary>
    /// <param name="seen">The identities of the frames that see this evaluation.</param>
    public void Stamp(List<long> seen) {
        if ((m_seenBy is { Length: 0 }) || ((m_seenBy is null) && (seen.Count == 0))) {
            m_seenBy = [];
            return;
        }
        m_seenBy = ((m_seenBy is null) ? [.. seen] : [.. m_seenBy.Where(predicate: seen.Contains)]);
    }
    /// <summary>Returns whether a frame saw every evaluation of the value.</summary>
    /// <param name="frame">The frame's identity.</param>
    /// <returns><see langword="true"/> when the value was evaluated and the frame saw each evaluation.</returns>
    public bool WasSeenBy(long frame) => ((m_seenBy is not null) && (Array.IndexOf(array: m_seenBy, value: frame) >= 0));
}

/// <summary>
/// The evaluations a compile session keeps for its later compiles, and the one door every kept evaluation passes:
/// a call of a document-level <c>function</c>, and the value of a document-level <c>let</c>. An
/// edit then evaluates again only what read what it changed, so a value factored into a shared <c>let</c> costs no more
/// to tune than the same value written in place.
/// <para>
/// The invariant: a kept evaluation is served only when everything its recorded evaluation read is the same now. Its
/// key holds what it was handed: the declaration's printed form (<see cref="PuckPrinter"/>, whose fixed point compiles
/// as the declaration does) with the file it was declared in, a call's arguments (their values exactly, when each is a
/// literal, a colour or a local: structure, member order, each scalar's kind and value, and the record a value carries,
/// the directory a string was written beside; otherwise each argument as written), the field and the position it lowers
/// at, the base path and the vocabulary. Its
/// record holds, in the order they were made, every read of a name that resolved outside the bindings the evaluation
/// made itself (<see cref="DocumentBindings{TValue}"/> reports each), with the declaration it found or that it found
/// none, and the value of every binding it took; and the declarations it expanded. Serving replays the record's reads
/// in order and stops at the first that differs, so it reads nothing the evaluation itself would not read.
/// </para>
/// <para>
/// Every read a record holds is asked again in the document's constants, so a lookup that asked any other frame the
/// evaluation did not make leaves the record unkept; the one exception is a call's read of its own parameter's value,
/// which the proof asks in the new call's body scope, made before the door, where it evaluates the new argument as the
/// body would. A by-need value (a call's argument, a block's <c>let</c>) is evaluated only through
/// <see cref="ByNeed"/>: what it reads and charges belongs to the frames begun before it was bound, never to the call
/// that bound it, and a frame that reads such a value without having seen its evaluation is not kept.
/// </para>
/// <para>
/// Any other read makes the record unkeepable: a vocabulary's own lowering of a value
/// (<see cref="IDocumentVocabulary.TryLowerValue"/> answering), a position the vocabulary does not keep
/// (<see cref="IDocumentVocabulary.KeepsAt"/>), a module instance's name, a template read as an arm, a write to the
/// source map, a binding evaluated in a scope the evaluation did not read, and any diagnostic or exception. A served
/// evaluation replays what it charged its budget (work, and how deep it nested) and the records its value carried, and
/// is never served where it would recur or overrun a limit the evaluation stayed within.
/// </para>
/// <para>
/// A vocabulary that reads the compilation's state outside its bindings where an evaluation can stand (a catalog in a
/// scope's annotations, read by <see cref="IDocumentVocabulary.TryLowerValue"/> even when it answers that it lowered
/// nothing) notes the read as a fact (<see cref="NoteFact"/>), which the proof asks again.
/// </para>
/// <para>
/// Where the guarantee stops: a vocabulary read of compile state that notes no fact; a compile that runs out of work budget, which may report the exhaustion at a
/// different place; and the thread's stack, which no record holds. Safe for concurrent compiles.
/// </para>
/// </summary>
public sealed class DocumentKeptEvaluations {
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
    // Each declaration whose latest recorded evaluations were not kept, by its printed digest, with how many in a row.
    private readonly ConcurrentDictionary<UInt128, int> m_unkept = new();

    /// <summary>Initializes a new instance of the <see cref="DocumentKeptEvaluations"/> class, keeping nothing.</summary>
    /// <param name="capacity">The most calls and bindings kept.</param>
    /// <param name="weightCapacity">The most bytes, estimated, the kept values and records hold.</param>
    public DocumentKeptEvaluations(int capacity = DefaultCapacity, long weightCapacity = DefaultWeightCapacity) {
        m_kept = new(capacity: capacity, weigh: static variants => variants.Sum(selector: static kept => kept.Weight), weightCapacity: weightCapacity);
    }

    /// <summary>Gets how many calls and bindings are kept.</summary>
    public int Count => m_kept.Count;

    // A kept evaluation's identity: the digest of its kind, declaration, field, base path and arguments, and the two
    // things the digest cannot spell, compared by identity: the position it lowers at and the vocabulary.
    private readonly record struct Key(UInt128 Digest, object? Position, IDocumentVocabulary Vocabulary);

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
    }
    // One read a recorded evaluation made, as it is proved again: the name, the field and position it was read for (a
    // fact read's position is the fact), the field being evaluated when it was read (which decides whether a binding
    // evaluated by the read checks its dimension), and the digest of what it found.
    private readonly record struct Read(ReadKind Kind, string Name, string? Field, object? Position, (bool Evaluating, string? Field, FieldUnit? Destination, FieldUnit? Active) State, UInt128 Digest);
    // A read as a recording holds it, the declaration or value it found still a node.
    private readonly record struct Found(ReadKind Kind, string Name, string? Field, object? Position, (bool Evaluating, string? Field, FieldUnit? Destination, FieldUnit? Active) State, object? Node);
    // A record of one evaluation.
    private sealed class Kept(Read[] reads, UInt128[] expanded, int work, int nesting, int expansion, JsonNode? value, Mark[] marks, long weight) {
        public Read[] Reads { get; } = reads;
        public UInt128[] Expanded { get; } = expanded;
        public int Work { get; } = work;
        public int Nesting { get; } = nesting;
        public int Expansion { get; } = expansion;
        public JsonNode? Value { get; } = value;
        public Mark[] Marks { get; } = marks;
        public long Weight { get; } = weight;
    }
    // A record a node of a kept value carries, at the node's place in a preorder walk of the value.
    private readonly record struct Mark(int Index, string? WrittenBeside);

    // What one evaluation in flight records: a frame per kept evaluation, nested as they nest, and a barrier frame for an
    // evaluation that reads for itself. A barrier hides the frames under it that began at or after its threshold: every
    // frame for a binding's own evaluation (long.MinValue), which is read as a value; and for a by-need argument's
    // evaluation, the frames begun at or after it was bound (the call reading it, and everything inside that call),
    // while the frames outside the call see the argument's reads as their own.
    // Each thread keeps the recorders its evaluations finished with, so a recording allocates its collections once.
    private sealed class Recorder {
        private const int MostSpare = 64;
        [ThreadStatic]
        private static Stack<Recorder>? Spare;
        [ThreadStatic]
        private static long NextId;

        public Recorder? Parent { get; private set; }
        public bool Barrier { get; private set; }
        // A frame's identity on its thread, never reused, which a by-need binding is stamped with (DocumentByNeed).
        public long Id { get; private set; }
        public long Since { get; private set; }
        // For a barrier, the least serial a frame under it must have begun at to be hidden from inside it.
        public long Threshold { get; private set; }
        // For a kept call, the serial its parameters were bound at (DocumentByNeed.BoundAt); otherwise long.MinValue.
        public long ArgumentsAt { get; private set; }
        // Whether the kept call's key holds its parameters' values, so reading them is no read its record proves.
        public bool ArgumentsKeyed { get; private set; }
        public int Work { get; private set; }
        public int Excluded { get; set; }
        public bool Tainted { get; set; }
        // The annotations of the scope a kept evaluation's proof asks its facts in; null for a barrier.
        public Dictionary<string, object?>? Annotations { get; private set; }
        public List<Found> Reads { get; } = [];
        // Each read once, by what decides its answer: a value read is memoized by the active destination too.
        public HashSet<(ReadKind Kind, string Name, string? Field, object? Position, FieldUnit? Active)> Seen { get; } = [];
        public HashSet<SyntaxNode> ExpandedNodes { get; } = new(comparer: ReferenceEqualityComparer.Instance);
        public HashSet<UInt128> ExpandedDigests { get; } = [];

        public static Recorder Rent(Recorder? parent, bool barrier, long since, int work, long threshold = long.MinValue, long argumentsAt = long.MinValue, bool argumentsKeyed = false, Dictionary<string, object?>? annotations = null) {
            var recorder = (((Spare is { Count: > 0 } spare) ? spare.Pop() : null) ?? new Recorder());

            (recorder.Parent, recorder.Barrier, recorder.Since, recorder.Work, recorder.Excluded, recorder.Tainted, recorder.Annotations) = (parent, barrier, since, work, 0, false, annotations);
            (recorder.Id, recorder.Threshold, recorder.ArgumentsAt, recorder.ArgumentsKeyed) = (++NextId, threshold, argumentsAt, argumentsKeyed);
            return recorder;
        }
        public static void Return(Recorder recorder) {
            recorder.Parent = null;
            recorder.Annotations = null;
            recorder.Reads.Clear();
            recorder.Seen.Clear();
            recorder.ExpandedNodes.Clear();
            recorder.ExpandedDigests.Clear();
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

    // The first frame at or under `frame` that a read on this thread reaches, `threshold` carrying the barriers passed:
    // a frame begun at or after the least threshold of the barriers above it is hidden.
    private static Recorder? Visible(Recorder? frame, ref long threshold) {
        for (; (frame is not null); frame = frame.Parent) {
            if (frame.Barrier) {
                threshold = Math.Min(val1: threshold, val2: frame.Threshold);
                if (threshold == long.MinValue) { return null; }
                continue;
            }
            if (frame.Since < threshold) { return frame; }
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

    /// <summary>Marks every evaluation being recorded on this thread as one that read something its record cannot
    /// hold, so it is not kept.</summary>
    internal static void Taint() {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            frame.Tainted = true;
        }
    }
    /// <summary>Notes a lookup of a name: what it found, or that it found nothing, in a frame each evaluation being
    /// recorded did not make, is one of its reads. A lookup that asked a frame outside the document's constants that the
    /// evaluation did not make (<paramref name="foreign"/>, the oldest such frame's serial, or <see cref="long.MaxValue"/>
    /// for none) read a namespace no proof asks again, so the evaluation is not kept.</summary>
    internal static void NoteBinding(string name, bool found, long foreign, DocumentBindingRole role, long serial, object? value) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if (DocumentBindingSerials.MadeSince(serial: serial, since: frame.Since)) {
                continue;
            }
            // A local the evaluation did not bind is a value it captured, which nothing keyed it by; a constant a scope
            // outside the document's own bound is one no proof asks again.
            if ((role == DocumentBindingRole.Local) || ((foreign != long.MaxValue) && !DocumentBindingSerials.MadeSince(serial: foreign, since: frame.Since))) {
                frame.Tainted = true;
                continue;
            }
            var kind = (found ? ReadKind.Declaration : ReadKind.Absent);

            if (frame.Seen.Add(item: (kind, name, null, null, null))) {
                frame.Reads.Add(item: new Found(Field: null, Kind: kind, Name: name, Node: value, Position: null, State: default));
            }
        }
    }
    /// <summary>Notes a binding's value taken for <paramref name="field"/> at <paramref name="position"/> (at no
    /// position when <see langword="null"/>): one of the reads of each evaluation being recorded that did not bind
    /// it. A by-need binding's value is noted by <see cref="ReadByNeed"/>.</summary>
    internal static void NoteValue(string name, string? field, object? position, long serial, JsonNode? value) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            // A binding the evaluation made evaluates in a scope its record never reads again.
            if (DocumentBindingSerials.MadeSince(serial: serial, since: frame.Since)) {
                frame.Tainted = true;
                continue;
            }
            Add(frame: frame, read: new Found(Field: field, Kind: ((position is null) ? ReadKind.Value : ReadKind.ValueAt), Name: name, Node: value, Position: position, State: DocumentLowering.FieldState));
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
        if (!Recording) { return; }
        var threshold = long.MaxValue;
        UInt128? answer = null;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if (!ReferenceEquals(objA: frame.Annotations, objB: scope.Annotations)) {
                frame.Tainted = true;
                continue;
            }
            Add(frame: frame, read: new Found(Field: null, Kind: ReadKind.Fact, Name: string.Empty, Node: (answer ??= fact.Ask(scope: scope)), Position: fact, State: default));
        }
    }
    /// <summary>Notes a write to the compilation's state outside its bindings (<see cref="DocumentCatalog"/>): no record
    /// holds a write to replay, so every evaluation being recorded is left unkept.</summary>
    public static void NoteWrite() {
        if (Recording) { Taint(); }
    }
    /// <summary>Notes a read of the compilation's state outside its bindings that no fact can ask again
    /// (<see cref="DocumentCatalog.Opaque{T}"/>): every evaluation being recorded is left unkept.</summary>
    public static void NoteUnheld() {
        if (Recording) { Taint(); }
    }
    private static void Add(Recorder frame, Found read) {
        if (frame.Seen.Add(item: (read.Kind, read.Name, read.Field, read.Position, read.State.Active))) { frame.Reads.Add(item: read); }
    }
    /// <summary>Notes a by-need binding's value taken: by a kept call whose parameter it is, a read its proof asks again
    /// in the new call's body scope; by a frame outside that call, nothing, when the frame saw the value's evaluation
    /// (<see cref="ByNeed"/>), and a read it cannot hold otherwise; and by any other frame, a read it cannot hold.</summary>
    /// <param name="name">The binding's name.</param>
    /// <param name="field">The field the value was taken for.</param>
    /// <param name="position">The position it was lowered at, or <see langword="null"/> for none.</param>
    /// <param name="binding">The by-need binding.</param>
    /// <param name="value">The value taken.</param>
    internal static void ReadByNeed(string name, string? field, object? position, DocumentByNeed binding, JsonNode? value) {
        var threshold = long.MaxValue;

        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            if (frame.ArgumentsAt == binding.BoundAt) {
                if (!frame.ArgumentsKeyed) {
                    Add(frame: frame, read: new Found(Field: field, Kind: ((position is null) ? ReadKind.Argument : ReadKind.ArgumentAt), Name: name, Node: value, Position: position, State: DocumentLowering.FieldState));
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
            frame.ExpandedNodes.Add(item: declaration);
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
            for (var frame = Top; (frame is not null) && (outside != long.MinValue); frame = frame.Parent) {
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
    /// parameters, each argument as written (<paramref name="written"/>) keying it.</param>
    /// <param name="written">The expression each parameter is bound to, as written at the call or as its default, and
    /// whether it is the default.</param>
    /// <param name="caller">The scope the call stands in.</param>
    /// <param name="fieldKey">The field the call's value fills.</param>
    /// <param name="body">The call's body scope, each parameter bound there by need, which <paramref name="evaluate"/>
    /// evaluates in.</param>
    /// <param name="boundAt">The serial the parameters were bound at (<see cref="DocumentByNeed.BoundAt"/>).</param>
    /// <param name="evaluate">The call's evaluation: its body inlined in <paramref name="body"/>.</param>
    /// <returns>The call's value, borrowed.</returns>
    internal static JsonNode? Call(DocumentCallable callee, JsonNode?[]? arguments, IReadOnlyList<(ExpressionNode Expression, bool IsDefault)> written, DocumentScope caller, string? fieldKey, DocumentScope body, long boundAt, Func<JsonNode?> evaluate) {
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
            return kept.Through(arguments: arguments, body: body, boundAt: boundAt, calling: caller, declaration: declaration, evaluate: evaluate, fieldKey: fieldKey, keyed: true, kind: 'F', position: position, scope: scope);
        }
        // Each argument as written keys the call, since a body may read a parameter's source as well as its value (an
        // operand inlines it); its value is a read the proof asks again in the new call's body scope. Where it was
        // written keys it too: a default's names resolve in the call's own invocation (another parameter), an argument's
        // where the call stands, and following a callable through either reads no value the proof asks again.
        var digests = new JsonNode?[written.Count];

        for (var index = 0; (index < digests.Length); index++) {
            if (Digests.Of(node: written[index].Expression) is not { } digest) { return evaluate(); }
            digests[index] = JsonValue.Create(value: $"{(written[index].IsDefault ? 'd' : 'a')}{digest.ToString(format: "x32", provider: CultureInfo.InvariantCulture)}");
        }
        return kept.Through(arguments: digests, body: body, boundAt: boundAt, calling: caller, declaration: declaration, evaluate: evaluate, fieldKey: fieldKey, keyed: false, kind: 'A', position: position, scope: scope);
    }
    /// <summary>Evaluates a document-level binding's value through the door, at no position or at
    /// <paramref name="position"/>: served from a kept evaluation that still stands, or evaluated and kept. A binding
    /// the door cannot key (one a template binds, one lowered at a value the caller is mapping) is evaluated as it
    /// stands.</summary>
    /// <param name="expression">The binding's expression.</param>
    /// <param name="lexical">The scope it evaluates in.</param>
    /// <param name="fieldKey">The field it is evaluated for.</param>
    /// <param name="position">The position it lowers at, or <see langword="null"/> for none.</param>
    /// <param name="evaluate">The binding's evaluation.</param>
    /// <returns>The binding's value, borrowed.</returns>
    internal static JsonNode? Binding(ExpressionNode expression, DocumentScope lexical, string? fieldKey, object? position, Func<JsonNode?> evaluate) {
        // A bound expression (a by-need argument, a vocabulary's argument) is evaluated where it was written, in a context
        // its text does not spell, so it is evaluated as it stands.
        if ((expression is DocumentBoundExpression) || (lexical.Budget.Kept is not { } kept) || !lexical.ReadsDocumentConstants || !lexical.Locals.IsEmpty || DocumentLowering.HasValueLocation(scope: lexical)) {
            return evaluate();
        }
        return kept.Through(arguments: [], body: null, boundAt: long.MinValue, calling: lexical, declaration: expression, evaluate: evaluate, fieldKey: fieldKey, keyed: false, kind: ((position is null) ? 'L' : 'P'), position: position, scope: lexical);
    }

    // The door: a record of this evaluation that still stands is served; otherwise the evaluation runs, recorded, and is
    // kept. `scope` is where the declaration's names resolve (the document's constants), `calling` where the call stands
    // (its expansions), and `body` a call's body scope, where its reads of its own parameters (bound at `boundAt`) are
    // proved; a call's record begins at `boundAt`, so its parameters are bindings it made.
    private JsonNode? Through(char kind, ExpressionNode declaration, DocumentScope scope, DocumentScope? body, long boundAt, bool keyed, DocumentScope calling, string? fieldKey, object? position, JsonNode?[] arguments, Func<JsonNode?> evaluate) {
        var budget = scope.Budget;

        if (!scope.Vocabulary.KeepsAt(context: position) || (Digests.Of(node: declaration) is not { } declared)) {
            return evaluate();
        }
        // A declaration not kept lately is evaluated as it stands, and recorded again now and then in case its later
        // calls are kept.
        if (m_unkept.TryGetValue(key: declared, value: out var unkept) && (unkept >= UnkeptLimit)) {
            m_unkept[declared] = (((unkept + 1) >= (UnkeptLimit * 64)) ? 0 : (unkept + 1));
            return evaluate();
        }
        var key = KeyOf(arguments: arguments, budget: budget, declared: declared, fieldKey: fieldKey, kind: kind, position: position, scope: scope);

        if (m_kept.TryGetValue(key: key, value: out var variants)) {
            foreach (var variant in variants) {
                if (Stands(body: body, budget: budget, calling: calling, kept: variant, scope: scope)) {
                    if (m_missed.ContainsKey(key: key.Digest)) { _ = m_missed.TryRemove(key: key.Digest, value: out _); }
                    return Serve(budget: budget, declaration: ((body is not null) ? declaration : null), kept: variant);
                }
            }
            // A key whose every variant fails again and again (a call in a loop, keyed by an argument as written whose
            // value each iteration changes) would record a variant only to evict it unserved; past the limit it is
            // evaluated as it stands, and recorded again now and then in case its calls settle.
            if (variants.Length >= MostVariants) {
                var missed = m_missed.AddOrUpdate(key: key.Digest, addValue: 1, updateValueFactory: static (_, run) => (run + 1));

                if ((missed > MissedLimit) && ((missed % (UnkeptLimit * 64)) != 0)) {
                    return evaluate();
                }
            }
        }
        return Record(argumentsAt: ((body is not null) ? boundAt : long.MinValue), budget: budget, declared: declared, evaluate: evaluate, key: key, keyed: keyed, scope: scope, variants: variants);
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

    private static Key KeyOf(char kind, UInt128 declared, DocumentScope scope, DocumentEvaluationBudget budget, string? fieldKey, object? position, JsonNode?[] arguments) {
        var hash = Fresh(held: ref KeyHasher);

        AppendKind(hash: hash, kind: kind);
        AppendDigest(digest: declared, hash: hash);
        AppendText(hash: hash, text: fieldKey);
        AppendText(hash: hash, text: (DocumentLowering.EntersOwnField(fieldKey: fieldKey) ? "=" : "~"));
        var destination = DocumentDimensions.DestinationOf(fieldKey: fieldKey, scope: scope);

        AppendText(hash: hash, text: ((destination is { } unit) ? $"{(unit.AdmitsUnits ? 'U' : 'R')}:{(unit.Degrees ? 'D' : 'C')}:{unit.Dimension}" : null));
        AppendText(hash: hash, text: scope.BasePath);
        foreach (var argument in arguments) {
            AppendValue(budget: budget, hash: hash, node: argument);
        }
        return new Key(Digest: hash.GetCurrentHashAsUInt128(), Position: position, Vocabulary: scope.Vocabulary);
    }

    // Whether a record still stands where it is asked for now: no declaration it expanded is being expanded (serving it
    // would hide a recursion), the budget has room for what it charged, and each read it made, made again in order,
    // finds what it found. A read that differs stops the proof, so the proof reads only what the evaluation would. A
    // call's reads of its own parameters are asked in its body scope (`body`), where the new call's arguments are bound
    // by need: a proof that reads one evaluates the argument as the body would, once for the proof and the call.
    private static bool Stands(Kept kept, DocumentScope scope, DocumentScope? body, DocumentScope calling, DocumentEvaluationBudget budget) {
        if (!budget.HasRoomFor(work: kept.Work, nesting: kept.Nesting, expansion: kept.Expansion)) {
            return false;
        }
        if (kept.Expanded.Length > 0) {
            foreach (var node in DocumentLowering.ExpandingFunctions(scope: calling)) {
                if ((Digests.Of(node: node) is { } expanding) && (Array.IndexOf(array: kept.Expanded, value: expanding) >= 0)) {
                    return false;
                }
            }
        }
        foreach (var read in kept.Reads) {
            switch (read.Kind) {
                case ReadKind.Declaration:
                    if (!scope.Constants.TryGetValue(key: read.Name, value: out var bound) || (Digests.Of(node: bound) != read.Digest)) {
                        return false;
                    }
                    break;
                case ReadKind.Absent:
                    if (scope.Constants.TryGetValue(key: read.Name, value: out _)) {
                        return false;
                    }
                    break;
                case ReadKind.Fact:
                    if (((IDocumentFact)read.Position!).Ask(scope: scope) != read.Digest) {
                        return false;
                    }
                    break;
                case ReadKind.Value or ReadKind.Argument: {
                        using var state = DocumentLowering.InFieldState(state: read.State);
                        var asked = ((read.Kind == ReadKind.Argument) ? body : scope);

                        if ((asked is null) || !asked.TryEvaluateBinding(fieldKey: read.Field, name: read.Name, value: out var value) || (ValueDigest(budget: budget, node: value) != read.Digest)) {
                            return false;
                        }
                        break;
                    }
                case ReadKind.ValueAt or ReadKind.ArgumentAt: {
                        using var state = DocumentLowering.InFieldState(state: read.State);
                        var asked = ((read.Kind == ReadKind.ArgumentAt) ? body : scope);

                        if ((asked is null) || !asked.TryLowerBindingAtHeld(fieldKey: read.Field, name: read.Name, position: read.Position!, value: out var lowered) || (ValueDigest(budget: budget, node: lowered) != read.Digest)) {
                            return false;
                        }
                        break;
                    }
            }
        }
        return budget.HasRoomFor(work: kept.Work, nesting: kept.Nesting, expansion: kept.Expansion);
    }
    // A served record charges what its evaluation charged, tells every evaluation it stands inside what it expanded (a
    // served call, the function itself too), and answers a copy of its value carrying the records the value carried.
    private static JsonNode? Serve(Kept kept, DocumentEvaluationBudget budget, SyntaxNode? declaration) {
        var threshold = long.MaxValue;

        budget.Replay(work: kept.Work, nesting: kept.Nesting, expansion: kept.Expansion);
        for (var frame = Visible(frame: Top, threshold: ref threshold); (frame is not null); frame = Visible(frame: frame.Parent, threshold: ref threshold)) {
            frame.ExpandedDigests.UnionWith(other: kept.Expanded);
            if (declaration is not null) { frame.ExpandedNodes.Add(item: declaration); }
        }
        var value = kept.Value?.DeepClone();

        if (kept.Marks.Length > 0) {
            var index = 0;
            var marks = 0;

            Apply(node: value);

            void Apply(JsonNode? node) {
                if ((marks < kept.Marks.Length) && (kept.Marks[marks].Index == index)) {
                    var mark = kept.Marks[marks++];

                    if ((mark.WrittenBeside is { } directory) && (node is JsonValue text)) { budget.NoteWrittenBeside(directory: directory, value: text); }
                }
                index++;
                switch (node) {
                    case JsonArray array:
                        foreach (var element in array) { Apply(node: element); }
                        break;
                    case JsonObject obj:
                        foreach (var (_, member) in obj) { Apply(node: member); }
                        break;
                }
            }
        }
        return value;
    }

    private JsonNode? Record(Key key, UInt128 declared, DocumentScope scope, DocumentEvaluationBudget budget, Kept[]? variants, long argumentsAt, bool keyed, Func<JsonNode?> evaluate) {
        var reported = scope.Diagnostics.Reported;
        // Every frame made from here on (its lambdas' and loops' locals) is the evaluation's own, and a call's from where
        // its parameters were bound. The clock advances, so a binding made after this record began is never mistaken
        // for one made before it.
        var since = ((argumentsAt != long.MinValue) ? argumentsAt : DocumentBindingSerials.Next());
        var frame = Recorder.Rent(annotations: scope.Annotations, argumentsAt: argumentsAt, argumentsKeyed: keyed, barrier: false, parent: Top, since: since, work: budget.Work);
        var depths = budget.BeginPeaks();
        JsonNode? value = null;
        var finished = false;

        Top = frame;
        // A failure is cleaned up in a finally, never caught and thrown again: each rethrow nests a dispatch of its own
        // on the stack, so a chain of recorded bindings failing deep down would overflow the stack it unwinds.
        try {
            value = evaluate();
            finished = true;
        } finally {
            if (!finished) {
                Top = frame.Parent;
                budget.EndPeaks(start: depths);
                Recorder.Return(recorder: frame);
                // An evaluation that failed inside one being recorded leaves that one's record without what followed.
                Taint();
            }
        }
        Top = frame.Parent;
        var (nesting, expansion) = budget.EndPeaks(start: depths);
        var work = ((budget.Work - frame.Work) - frame.Excluded);

        var threshold = long.MaxValue;

        for (var outer = Visible(frame: Top, threshold: ref threshold); (outer is not null); outer = Visible(frame: outer.Parent, threshold: ref threshold)) {
            outer.ExpandedDigests.UnionWith(other: frame.ExpandedDigests);
        }
        var kept = ((frame.Tainted || (scope.Diagnostics.Reported != reported) || (work < MinimumWork))
            ? null
            : Keep(budget: budget, frame: frame, value: value, work: work, nesting: nesting, expansion: expansion));

        Recorder.Return(recorder: frame);
        if (kept is null) {
            _ = m_unkept.AddOrUpdate(key: declared, addValue: 1, updateValueFactory: static (_, run) => (run + 1));
            return value;
        }
        if (m_unkept.ContainsKey(key: declared)) { _ = m_unkept.TryRemove(key: declared, value: out _); }
        m_kept.Set(key: key, value: ((variants is null) ? [kept] : [kept, .. variants.Take(count: (MostVariants - 1))]));
        budget.CountKept();
        return value;
    }
    // The record of a finished evaluation: its reads as digests, what it expanded, and a copy of its value with the
    // records the value's nodes carry. Null when a read cannot be spelled as a digest.
    private static Kept? Keep(Recorder frame, DocumentEvaluationBudget budget, JsonNode? value, int work, int nesting, int expansion) {
        var reads = new Read[frame.Reads.Count];

        for (var index = 0; (index < reads.Length); index++) {
            var found = frame.Reads[index];
            UInt128 digest;

            switch (found.Kind) {
                case ReadKind.Declaration:
                    if ((found.Node is not ExpressionNode bound) || (Digests.Of(node: bound) is not { } printed)) { return null; }
                    digest = printed;
                    break;
                case ReadKind.Absent:
                    digest = default;
                    break;
                case ReadKind.Fact:
                    digest = (UInt128)found.Node!;
                    break;
                default:
                    digest = ValueDigest(budget: budget, node: (JsonNode?)found.Node);
                    break;
            }
            reads[index] = new Read(Digest: digest, Field: found.Field, Kind: found.Kind, Name: found.Name, Position: found.Position, State: found.State);
        }
        var expanded = new HashSet<UInt128>(collection: frame.ExpandedDigests);

        foreach (var node in frame.ExpandedNodes) {
            if (Digests.Of(node: node) is not { } digest) { return null; }
            expanded.Add(item: digest);
        }
        var marks = new List<Mark>();
        var nodes = 0;
        var refused = false;

        Collect(node: value);
        // A value carrying a refusal's placeholder stands for a mistake reported elsewhere, which a copy would serve as
        // a plain value; such an evaluation is not kept.
        if (refused) { return null; }

        return new Kept(
            expanded: [.. expanded],
            expansion: expansion,
            marks: [.. marks],
            nesting: nesting,
            reads: reads,
            value: value?.DeepClone(),
            weight: (512L + (64L * (nodes + reads.Length + expanded.Count))),
            work: work
        );

        void Collect(JsonNode? node) {
            var written = (((node is JsonValue text) && budget.TryGetWrittenBeside(directory: out var directory, value: text)) ? directory : null);

            if (written is not null) {
                marks.Add(item: new Mark(Index: nodes, WrittenBeside: written));
            }
            refused |= DocumentLowering.IsRefusedRead(value: node);
            nodes++;
            switch (node) {
                case JsonArray array:
                    foreach (var element in array) { Collect(node: element); }
                    break;
                case JsonObject obj:
                    foreach (var (_, member) in obj) { Collect(node: member); }
                    break;
            }
        }
    }

    // A value's digest within one compilation, held by its node: what a binding found, proved against what it found
    // when it was recorded.
    private static UInt128 ValueDigest(DocumentEvaluationBudget budget, JsonNode? node) {
        if (node is null) { return default; }
        var held = budget.KeptDigests;

        if (!held.TryGetValue(key: node, value: out var digest)) {
            var hash = Fresh(held: ref ValueHasher);

            AppendValue(budget: budget, hash: hash, node: node);
            held[node] = digest = hash.GetCurrentHashAsUInt128();
        }
        return digest;
    }
    // A value exactly: its structure, each object's members in order, each scalar's kind and value as it is held, and
    // the record its nodes carry (the directory a string was written beside).
    private static void AppendValue(XxHash128 hash, JsonNode? node, DocumentEvaluationBudget budget) {
        Span<byte> tag = stackalloc byte[1];

        switch (node) {
            case null:
                tag[0] = 0;
                hash.Append(source: tag);
                return;
            case JsonArray array:
                tag[0] = 1;
                hash.Append(source: tag);
                AppendCount(count: array.Count, hash: hash);
                foreach (var element in array) { AppendValue(budget: budget, hash: hash, node: element); }
                break;
            case JsonObject obj:
                tag[0] = 2;
                hash.Append(source: tag);
                AppendCount(count: obj.Count, hash: hash);
                foreach (var (name, member) in obj) {
                    AppendText(hash: hash, text: name);
                    AppendValue(budget: budget, hash: hash, node: member);
                }
                break;
            case JsonValue scalar:
                // A refusal's placeholder (DocumentLowering.IsRefusedRead) is no value: a read that found one finds
                // something else than the value it stands in for, which its consumers propagate rather than read.
                tag[0] = (byte)(DocumentLowering.IsRefusedRead(value: scalar) ? 4 : 3);
                hash.Append(source: tag);
                AppendScalar(hash: hash, scalar: scalar);
                if (budget.TryGetWrittenBeside(directory: out var directory, value: scalar)) {
                    AppendText(hash: hash, text: directory);
                }
                break;
        }
    }
    private static void AppendScalar(XxHash128 hash, JsonValue scalar) {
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
    // Text, length first, so two texts never run together; null apart from every text.
    private static void AppendText(XxHash128 hash, string? text) {
        AppendCount(count: (text?.Length ?? -1), hash: hash);
        if (text is not null) { hash.Append(source: MemoryMarshal.AsBytes(span: text.AsSpan())); }
    }

    // Each declaration's digest, held by its node: its printed form (PuckPrinter, whose output compiles as the
    // declaration does, wherever it stands in its file), the file that declared it, and whether a read of its value is
    // refused. A library's declarations are parsed once for every compile that imports it, so its digests are too.
    private static class Digests {
        private static readonly Puck.Abstractions.CodeDerivedTable<SyntaxNode, Digest> Held = new();

        private sealed class Digest(UInt128? value) {
            public UInt128? Value { get; } = value;
        }

        public static UInt128? Of(SyntaxNode node) => Held.GetValue(key: node, derive: static node => new Digest(value: Print(node: node))).Value;

        private static UInt128? Print(SyntaxNode node) {
            var text = new StringBuilder();

            try {
                switch (node) {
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
            } catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or ArgumentException) {
                return null;
            }
            if (node is ExpressionNode declared) {
                text.Append(value: '\0').Append(value: DocumentScope.DefinitionPathOf(value: declared));
                if (DocumentScope.IsRefusedBinding(expression: declared)) { text.Append(value: "\0refused"); }
            }
            var hash = new XxHash128();

            AppendText(hash: hash, text: text.ToString());
            return hash.GetCurrentHashAsUInt128();
        }
    }
}
