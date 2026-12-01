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

/// <summary>
/// The evaluations a compile session keeps for its later compiles, and the one door every kept evaluation passes:
/// a call of a document-level <c>function</c> with value arguments, and the value of a document-level <c>let</c>. An
/// edit then evaluates again only what read what it changed, so a value factored into a shared <c>let</c> costs no more
/// to tune than the same value written in place.
/// <para>
/// The invariant: a kept evaluation is served only when everything its recorded evaluation read is the same now. Its
/// key holds what it was handed: the declaration's printed form (<see cref="PuckPrinter"/>, whose fixed point compiles
/// as the declaration does) with the file it was declared in, the argument values exactly (structure, member order,
/// each scalar's kind and value, and the records a value carries: the directory a string was written beside and the
/// dimension an argument carried), the field and the position it lowers at, the base path and the vocabulary. Its
/// record holds, in the order they were made, every read of a name that resolved outside the bindings the evaluation
/// made itself (<see cref="DocumentBindings{TValue}"/> reports each), with the declaration it found or that it found
/// none, and the value of every binding it took; and the declarations it expanded. Serving replays the record's reads
/// in order and stops at the first that differs, so it reads nothing the evaluation itself would not read.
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
/// Where the guarantee stops: a vocabulary's <see cref="IDocumentVocabulary.TryLowerValue"/> that reads compile state
/// and answers that it lowered nothing; a compile that runs out of work budget, which may report the exhaustion at a
/// different place; and the thread's stack, which no record holds. Safe for concurrent compiles.
/// </para>
/// </summary>
public sealed class DocumentKeptEvaluations {
    /// <summary>The most distinct calls and bindings a session keeps.</summary>
    public const int DefaultCapacity = (1 << 17);
    /// <summary>The most bytes, estimated, a session's kept evaluations hold.</summary>
    public const long DefaultWeightCapacity = (256L << 20);
    // The least work an evaluation charges to be kept: below it, proving a record costs about what evaluating does.
    private const int MinimumWork = 32;
    // The most records one call or binding keeps, newest first: the values it read before and after an edit.
    private const int MostVariants = 4;
    // How many evaluations of one declaration charge under MinimumWork before the door stops recording it.
    private const int SmallLimit = 3;

    private readonly CodeDerivedCache<Key, Kept[]> m_kept;
    // Each declaration whose recent evaluations were too small to keep, by its printed digest, with how many in a row.
    private readonly ConcurrentDictionary<UInt128, int> m_small = new();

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
    }
    // One read a recorded evaluation made, as it is proved again: the name, the field and position it was read for,
    // the field being evaluated when it was read (which decides whether a binding evaluated by the read checks its
    // dimension), and the digest of what it found.
    private readonly record struct Read(ReadKind Kind, string Name, string? Field, object? Position, (bool Evaluating, string? Field) State, UInt128 Digest);
    // A read as a recording holds it, the declaration or value it found still a node.
    private readonly record struct Found(ReadKind Kind, string Name, string? Field, object? Position, (bool Evaluating, string? Field) State, object? Node);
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
    private readonly record struct Mark(int Index, string? WrittenBeside, object? Carried);

    // What one evaluation in flight records: a frame per kept evaluation, nested as they nest, and a barrier frame for a
    // binding's own evaluation, which reads for itself and is read as a value.
    private sealed class Recorder(Recorder? parent, bool barrier, long since, int work) {
        public Recorder? Parent { get; } = parent;
        public bool Barrier { get; } = barrier;
        public long Since { get; } = since;
        public int Work { get; } = work;
        public int Excluded { get; set; }
        public bool Tainted { get; set; }
        public List<Found> Reads { get; } = [];
        public HashSet<(ReadKind Kind, string Name, string? Field, object? Position)> Seen { get; } = [];
        public HashSet<SyntaxNode> ExpandedNodes { get; } = new(comparer: ReferenceEqualityComparer.Instance);
        public HashSet<UInt128> ExpandedDigests { get; } = [];
    }

    [ThreadStatic]
    private static Recorder? Top;

    /// <summary>Gets whether an evaluation on this thread is being recorded, so a reader notes its read.</summary>
    internal static bool Recording => (Top is { Barrier: false });

    /// <summary>Marks every evaluation being recorded on this thread as one that read something its record cannot
    /// hold, so it is not kept.</summary>
    internal static void Taint([System.Runtime.CompilerServices.CallerFilePath] string file = "", [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) {
        if (Top is { Barrier: false } top && !top.Tainted) { Why($"taint {Path.GetFileName(file)}:{line}"); }
        for (var frame = Top; (frame is { Barrier: false }); frame = frame.Parent) {
            frame.Tainted = true;
        }
    }
    /// <summary>SCRATCH.</summary>
    public static readonly ConcurrentDictionary<string, int> WhyCounts = new();
    internal static void Why(string reason) => WhyCounts.AddOrUpdate(reason, 1, static (_, n) => n + 1);
    /// <summary>Notes a lookup of a name: what it found, or that it found nothing, in a frame each evaluation being
    /// recorded did not make, is one of its reads.</summary>
    internal static void NoteBinding(string name, bool found, DocumentBindingRole role, long serial, object? value) {
        for (var frame = Top; (frame is { Barrier: false }); frame = frame.Parent) {
            if (DocumentBindingSerials.MadeSince(serial: serial, since: frame.Since)) {
                continue;
            }
            // A local the evaluation did not bind is a value it captured, which nothing keyed it by.
            if (role == DocumentBindingRole.Local) {
                if (!frame.Tainted) { Why("local " + name); }
                frame.Tainted = true;
                continue;
            }
            var kind = (found ? ReadKind.Declaration : ReadKind.Absent);

            if (frame.Seen.Add(item: (kind, name, null, null))) {
                frame.Reads.Add(item: new Found(Field: null, Kind: kind, Name: name, Node: value, Position: null, State: default));
            }
        }
    }
    /// <summary>Notes a binding's value taken for <paramref name="field"/> at <paramref name="position"/> (at no
    /// position when <see langword="null"/>): one of the reads of each evaluation being recorded that did not bind
    /// it.</summary>
    internal static void NoteValue(string name, string? field, object? position, long serial, JsonNode? value) {
        for (var frame = Top; (frame is { Barrier: false }); frame = frame.Parent) {
            // A binding the evaluation made evaluates in a scope its record never reads again.
            if (DocumentBindingSerials.MadeSince(serial: serial, since: frame.Since)) {
                if (!frame.Tainted) { Why("internal binding " + name); }
                frame.Tainted = true;
                continue;
            }
            var kind = ((position is null) ? ReadKind.Value : ReadKind.ValueAt);

            if (frame.Seen.Add(item: (kind, name, field, position))) {
                frame.Reads.Add(item: new Found(Field: field, Kind: kind, Name: name, Node: value, Position: position, State: DocumentLowering.FieldState));
            }
        }
    }
    /// <summary>Notes a function's expansion, which a served evaluation must not repeat inside itself.</summary>
    internal static void NoteExpansion(SyntaxNode declaration) {
        for (var frame = Top; (frame is { Barrier: false }); frame = frame.Parent) {
            frame.ExpandedNodes.Add(item: declaration);
        }
    }

    /// <summary>Begins a binding's own evaluation inside whatever is being recorded: the binding is read as a value, so
    /// what it reads and charges is its own, never the reader's.</summary>
    /// <param name="budget">The compilation's budget.</param>
    /// <returns>The scope that ends the binding's evaluation.</returns>
    internal static BindingScope Bind(DocumentEvaluationBudget budget) {
        if (Top is null) { return default; }
        Top = new Recorder(barrier: true, parent: Top, since: 0, work: budget.Work);
        return new BindingScope(budget: budget);
    }
    /// <summary>A binding's evaluation begun by <see cref="Bind"/>.</summary>
    internal readonly struct BindingScope(DocumentEvaluationBudget? budget) : IDisposable {
        /// <summary>Ends the binding's evaluation: what it charged is excluded from every evaluation it stood inside.</summary>
        public void Dispose() {
            if ((budget is null) || (Top is not { Barrier: true } barrier)) { return; }
            var spent = (budget.Work - barrier.Work);

            Top = barrier.Parent;
            for (var frame = Top; (frame is { Barrier: false }); frame = frame.Parent) {
                frame.Excluded += spent;
            }
        }
    }

    /// <summary>Evaluates a call of a document-level function through the door: served from a kept evaluation that
    /// still stands, or evaluated and kept. A call the door cannot key (a lambda, a function argument, a function
    /// declared inside a template) is evaluated as it stands. The body's evaluation never writes the source map under
    /// the caller's value: the body is not what the caller wrote there.</summary>
    /// <param name="callee">The function.</param>
    /// <param name="body">The scope the body evaluates in, its parameters bound.</param>
    /// <param name="caller">The scope the call stands in.</param>
    /// <param name="fieldKey">The field the call's value fills.</param>
    /// <param name="evaluate">The body's evaluation.</param>
    /// <param name="since">The serial the first frame binding the call's parameters took or would take
    /// (<see cref="DocumentBindingSerials.Peek"/> before they were bound): the call's own bindings are those made since.</param>
    /// <returns>The call's value, borrowed.</returns>
    internal static JsonNode? Call(DocumentCallable callee, DocumentScope body, DocumentScope caller, string? fieldKey, Func<JsonNode?> evaluate, long since) {
        using var cleared = DocumentLowering.ClearValueLocation(scope: body);

        if ((body.Budget.Kept is not { } kept) ||
            callee.Captures ||
            (callee.Builtin is not null) ||
            (callee.Declaration is not FunctionExpressionNode declaration) ||
            !ReferenceEquals(objA: body.Constants, objB: callee.Scope.Constants) ||
            !callee.Scope.ReadsDocumentConstants) {
            Why($"call-refused captures={callee.Captures} fn={callee.Declaration is FunctionExpressionNode} same={ReferenceEquals(body.Constants, callee.Scope.Constants)} doc={callee.Scope.ReadsDocumentConstants}");
            return evaluate();
        }
        var arguments = new JsonNode?[callee.Parameters.Count];

        for (var index = 0; (index < arguments.Length); index++) {
            if (!body.Locals.TryGetValue(key: callee.Parameters[index].Name, value: out arguments[index])) {
                return evaluate();
            }
        }
        return kept.Through(arguments: arguments, calling: caller, declaration: declaration, evaluate: evaluate, fieldKey: fieldKey, kind: 'F', position: DocumentLowering.MemberContext(scope: body), scope: body, since: since);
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
        if ((lexical.Budget.Kept is not { } kept) || !lexical.ReadsDocumentConstants || !lexical.Locals.IsEmpty || DocumentLowering.HasValueLocation(scope: lexical)) {
            Why($"binding-refused doc={lexical.ReadsDocumentConstants} locals={lexical.Locals.IsEmpty} loc={DocumentLowering.HasValueLocation(lexical)} pos={position is not null}");
            return evaluate();
        }
        return kept.Through(arguments: [], calling: lexical, declaration: expression, evaluate: evaluate, fieldKey: fieldKey, kind: ((position is null) ? 'L' : 'P'), position: position, scope: lexical, since: DocumentBindingSerials.Peek());
    }

    private JsonNode? Through(char kind, ExpressionNode declaration, DocumentScope scope, DocumentScope calling, string? fieldKey, object? position, JsonNode?[] arguments, Func<JsonNode?> evaluate, long since) {
        var budget = scope.Budget;

        if (!scope.Vocabulary.KeepsAt(context: position) || (Digests.Of(node: declaration) is not { } declared)) {
            return evaluate();
        }
        var small = (m_small.TryGetValue(key: declared, value: out var smallRun) && (smallRun >= SmallLimit));

        if (small) { return evaluate(); }
        var key = KeyOf(arguments: arguments, budget: budget, declared: declared, fieldKey: fieldKey, kind: kind, position: position, scope: scope);

        if (m_kept.TryGetValue(key: key, value: out var variants)) {
            foreach (var variant in variants) {
                if (Stands(budget: budget, calling: calling, kept: variant, scope: scope)) {
                    Why("served");
                    return Serve(budget: budget, kept: variant);
                }
            }
            Why("stale");
        }
        return Record(budget: budget, declared: declared, evaluate: evaluate, key: key, scope: scope, since: since, variants: variants);
    }

    private static Key KeyOf(char kind, UInt128 declared, DocumentScope scope, DocumentEvaluationBudget budget, string? fieldKey, object? position, JsonNode?[] arguments) {
        var hash = new XxHash128();

        AppendText(hash: hash, text: kind.ToString());
        AppendDigest(digest: declared, hash: hash);
        AppendText(hash: hash, text: fieldKey);
        AppendText(hash: hash, text: (DocumentLowering.EntersOwnField(fieldKey: fieldKey) ? "=" : "~"));
        AppendText(hash: hash, text: scope.BasePath);
        foreach (var argument in arguments) {
            AppendValue(budget: budget, hash: hash, node: argument);
        }
        return new Key(Digest: hash.GetCurrentHashAsUInt128(), Position: position, Vocabulary: scope.Vocabulary);
    }

    // Whether a record still stands where it is asked for now: no declaration it expanded is being expanded (serving it
    // would hide a recursion), the budget has room for what it charged, and each read it made, made again in order,
    // finds what it found. A read that differs stops the proof, so the proof reads only what the evaluation would.
    private static bool Stands(Kept kept, DocumentScope scope, DocumentScope calling, DocumentEvaluationBudget budget) {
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
                case ReadKind.Value: {
                        using var state = DocumentLowering.InFieldState(state: read.State);

                        if (!scope.TryEvaluateBinding(fieldKey: read.Field, name: read.Name, value: out var value) || (ValueDigest(budget: budget, node: value) != read.Digest)) {
                            return false;
                        }
                        break;
                    }
                case ReadKind.ValueAt: {
                        using var state = DocumentLowering.InFieldState(state: read.State);

                        if (!scope.TryLowerBindingAtHeld(fieldKey: read.Field, name: read.Name, position: read.Position!, value: out var lowered) || (ValueDigest(budget: budget, node: lowered) != read.Digest)) {
                            return false;
                        }
                        break;
                    }
            }
        }
        return budget.HasRoomFor(work: kept.Work, nesting: kept.Nesting, expansion: kept.Expansion);
    }
    // A served record charges what its evaluation charged, tells every evaluation it stands inside what it expanded,
    // and answers a copy of its value carrying the records the value carried.
    private static JsonNode? Serve(Kept kept, DocumentEvaluationBudget budget) {
        budget.Replay(work: kept.Work, nesting: kept.Nesting, expansion: kept.Expansion);
        for (var frame = Top; (frame is { Barrier: false }); frame = frame.Parent) {
            frame.ExpandedDigests.UnionWith(other: kept.Expanded);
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
                    if ((mark.Carried is { } carried) && (node is not null)) { DocumentDimensions.SetCarried(dimension: carried, value: node); }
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

    private JsonNode? Record(Key key, UInt128 declared, DocumentScope scope, DocumentEvaluationBudget budget, Kept[]? variants, Func<JsonNode?> evaluate, long since) {
        var reported = scope.Diagnostics.Reported;
        var frame = new Recorder(barrier: false, parent: Top, since: since, work: budget.Work);
        var depths = budget.BeginPeaks();
        JsonNode? value;

        Top = frame;
        try {
            value = evaluate();
        } catch {
            Top = frame.Parent;
            budget.EndPeaks(start: depths);
            // An evaluation that failed inside one being recorded leaves that one's record without what followed.
            Taint();
            throw;
        }
        Top = frame.Parent;
        var (nesting, expansion) = budget.EndPeaks(start: depths);
        var work = ((budget.Work - frame.Work) - frame.Excluded);

        for (var outer = Top; (outer is { Barrier: false }); outer = outer.Parent) {
            outer.ExpandedDigests.UnionWith(other: frame.ExpandedDigests);
        }
        if (frame.Tainted || (scope.Diagnostics.Reported != reported)) {
            Why(frame.Tainted ? $"tainted {key.Position}" : "diagnostic");
            return value;
        }
        if (work < MinimumWork) {
            Why("small");
            _ = m_small.AddOrUpdate(key: declared, addValue: 1, updateValueFactory: static (_, run) => (run + 1));
            return value;
        }
        if (m_small.ContainsKey(key: declared)) { _ = m_small.TryRemove(key: declared, value: out _); }
        Why("recorded");
        var keptNow = Keep(budget: budget, frame: frame, value: value, work: work, nesting: nesting, expansion: expansion);

        if (keptNow is null) { Why("keep-failed"); }
        if (keptNow is { } kept) {
            var held = ((variants is null) ? [kept] : (Kept[])[kept, .. variants.Take(count: (MostVariants - 1))]);

            m_kept.Set(key: key, value: held);
            budget.CountKept();
        }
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

        Collect(node: value);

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
            var carried = ((node is not null) ? DocumentDimensions.CarriedBy(value: node) : null);

            if ((written is not null) || (carried is not null)) {
                marks.Add(item: new Mark(Carried: carried, Index: nodes, WrittenBeside: written));
            }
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
            var hash = new XxHash128();

            AppendValue(budget: budget, hash: hash, node: node);
            held[node] = digest = hash.GetCurrentHashAsUInt128();
        }
        return digest;
    }
    // A value exactly: its structure, each object's members in order, each scalar's kind and value as it is held, and
    // the records its nodes carry (the directory a string was written beside, the dimension an argument carried).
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
                tag[0] = 3;
                hash.Append(source: tag);
                AppendScalar(hash: hash, scalar: scalar);
                if (budget.TryGetWrittenBeside(directory: out var directory, value: scalar)) {
                    AppendText(hash: hash, text: directory);
                }
                break;
        }
        if (DocumentDimensions.CarriedBy(value: node) is { } carried) {
            AppendText(hash: hash, text: carried.ToString());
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
                            text.Append(value: parameter.Name).Append(value: '=');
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
