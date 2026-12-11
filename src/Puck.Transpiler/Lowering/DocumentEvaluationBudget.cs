using Puck.Abstractions.Jobs;
using Puck.Abstractions.Waiting;
using Puck.Transpiler.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Puck.Transpiler.Lowering;

internal readonly record struct DocumentDepth(int Evaluation, int Expansion, int Bindings) {
    public static DocumentDepth operator +(DocumentDepth left, DocumentDepth right) =>
        new(Evaluation: (left.Evaluation + right.Evaluation), Expansion: (left.Expansion + right.Expansion), Bindings: (left.Bindings + right.Bindings));

    public static DocumentDepth operator -(DocumentDepth left, DocumentDepth right) =>
        new(Evaluation: (left.Evaluation - right.Evaluation), Expansion: (left.Expansion - right.Expansion), Bindings: (left.Bindings - right.Bindings));

    public static DocumentDepth Max(DocumentDepth left, DocumentDepth right) =>
        new(Evaluation: Math.Max(val1: left.Evaluation, val2: right.Evaluation), Expansion: Math.Max(val1: left.Expansion, val2: right.Expansion), Bindings: Math.Max(val1: left.Bindings, val2: right.Bindings));
}

/// <summary>Shared limits for one compilation, including nested bindings, templates and collection operations.</summary>
public sealed class DocumentEvaluationBudget {
    /// <summary>The maximum elements in one compile-time collection.</summary>
    public const int CollectionLimit = 1_000_000;
    /// <summary>The maximum simultaneously active expansions across a compile's call stack.</summary>
    public const int DepthLimit = 64;
    /// <summary>The maximum active chain of detached binding and argument evaluations.</summary>
    public const int BindingDepthLimit = 96;
    /// <summary>The maximum source or generated string length in characters.</summary>
    public const int TextLimit = 4_000_000;
    /// <summary>The maximum evaluated nodes and generated collection elements in one compilation. A world composed of
    /// modules expands them in one compilation, where the same content split into documents would compile in several,
    /// so the limit holds a whole building of modules (the gallery, twelve game stations of every catalog game among its
    /// rooms, spends about a quarter of it) and stops only a runaway generation.</summary>
    public const int WorkLimit = 256_000_000;

    // Each charged level can cross lowering, binding and proof frames before the next budget check.
    // Reserve 16 KiB per level for those frames and 1 MiB for entry, diagnostics and traversal of a value.
    private const int StackBytes = (1 << 20) + ((Puck.State.ExpressionSpelling.MaxNesting + DepthLimit + BindingDepthLimit) << 14);
    private static readonly StackLane Lowering = new(name: "puck lowering", stackBytes: StackBytes);
    private static readonly WaitReason LoweringWait = new(Subsystem: "puck", WaitsFor: "document lowering");

    private DocumentDepth m_depth;
    private int m_work;
    private DocumentDepth m_peak;
    private int m_keptServed;
    private int m_keptRecorded;
    private int m_keptMissed;
    private int m_keptWork;
    private Dictionary<JsonNode, UInt128>? m_keptDigests;
    private Dictionary<string, object?>? m_catalogs;
    internal Dictionary<string, object?> Catalogs => (m_catalogs ??= new(comparer: StringComparer.Ordinal));
    private readonly List<(string? SourcePath, SourceSpan Span, string Label)> m_expansionFrames = [];
    private readonly List<string> m_bindingNames = [];
    // Each string node a vocabulary recorded as written beside a directory, by reference, so a record follows the node
    // through every copy this budget makes. The budget lives for one compilation, which holds the nodes it noted until it
    // ends: a weak table's handle a node cost more than the nodes it would have let go.
    [SideTable(reason: "records the directory each node was written beside, carried through copies")]
    private Dictionary<JsonNode, string>? m_writtenBeside;

    /// <summary>Gets the cancellation signal shared by all evaluations in this compilation.</summary>
    public CancellationToken CancellationToken { get; init; }
    /// <summary>Gets the work units charged so far, of the <see cref="WorkLimit"/> a compilation may spend, kept
    /// evaluations served included (<see cref="KeptWork"/>).</summary>
    public int Work => m_work;
    internal DocumentDepth Depth => m_depth;

    /// <summary>Runs a document's lowering on a stack sized for the shared depth limits.</summary>
    /// <typeparam name="T">The result of lowering.</typeparam>
    /// <param name="lower">The lowering to run.</param>
    /// <returns>The result of lowering.</returns>
    public static T RunLowering<T>(Func<T> lower) => (OperatingSystem.IsBrowser()
        ? lower()
        : Lowering.Run(state: lower, work: static lower => lower(), reason: in LoweringWait));
    /// <summary>Gets the evaluations the compilation's session keeps for its later compiles, or <see langword="null"/>
    /// for a compilation that keeps none and is served none.</summary>
    public DocumentKeptEvaluations? Kept { get; init; }
    /// <summary>Gets the compile cache view opened for this compilation's code and vocabulary, if any.</summary>
    public IDocumentKeptPersistence? KeptPersistence { get; init; }
    /// <summary>Gets the profile this compilation's function and template expansions charge, or <see langword="null"/>
    /// for none (<see cref="DocumentLowering.ExpandFunction"/>).</summary>
    public DocumentEvaluationProfile? Profile { get; init; }
    internal long Serial => (field != 0 ? field : field = DocumentBindingSerials.Next());
    /// <summary>Gets how many kept evaluations this compilation was served.</summary>
    public int KeptServed => m_keptServed;
    /// <summary>Gets how many of its evaluations this compilation kept for later compiles.</summary>
    public int KeptRecorded => m_keptRecorded;
    /// <summary>Gets how many kept lookups had no usable record after checking the cache and its proofs.</summary>
    public int KeptMissed => m_keptMissed;
    /// <summary>Gets the work units the kept evaluations this compilation was served charged in its place: work it
    /// counted but did not do.</summary>
    public int KeptWork => m_keptWork;
    // A value's digest by its node, for the kept evaluations' proofs; a node is one value for the compilation's life.
    internal Dictionary<JsonNode, UInt128> KeptDigests => (m_keptDigests ??= new(comparer: ReferenceEqualityComparer.Instance));

    // Whether an evaluation that charged `work` and nested `nesting` evaluations and `expansion` expansions past where it
    // began fits in what this compilation has left, from where it stands now.
    internal bool HasRoomFor(int work, DocumentDepth height) => (work <= (WorkLimit - m_work)) && Fits(depth: (m_depth + height));
    private static bool Fits(DocumentDepth depth) =>
        (depth.Evaluation <= Puck.State.ExpressionSpelling.MaxNesting) && (depth.Expansion <= DepthLimit) && (depth.Bindings <= BindingDepthLimit);
    // Charges a kept evaluation's work as it is served, and its nesting as the deepest it reached from here.
    internal void Replay(int work, DocumentDepth height) {
        CancellationToken.ThrowIfCancellationRequested();
        m_work += work;
        m_keptWork += work;
        m_keptServed++;
        Observe(depth: (m_depth + height));
    }
    internal void CountKept() => m_keptRecorded++;
    internal void CountKeptMiss() => m_keptMissed++;

    // A memo read contributes exactly the height its evaluation would have reached. A read beyond the limit is
    // evaluated again to report the authoring chain at the same source as a cold read.
    internal bool ReadHeight(DocumentDepth height) {
        var depth = (m_depth + height);

        if (!Fits(depth: depth)) { return false; }
        Observe(depth: depth);
        return true;
    }
    private void Observe(DocumentDepth depth) => m_peak = DocumentDepth.Max(left: m_peak, right: depth);

    internal (int Work, int Served, int Recorded, int KeptWork, DocumentDepth Peak) ProofCheckpoint() =>
        (m_work, m_keptServed, m_keptRecorded, m_keptWork, m_peak);

    internal void RestoreProof((int Work, int Served, int Recorded, int KeptWork, DocumentDepth Peak) checkpoint) =>
        (m_work, m_keptServed, m_keptRecorded, m_keptWork, m_peak) = checkpoint;

    internal PeakScope MeasureHeight() {
        var scope = new PeakScope(budget: this, baseline: m_depth, previous: m_peak);

        m_peak = m_depth;
        return scope;
    }

    internal readonly struct PeakScope(DocumentEvaluationBudget budget, DocumentDepth baseline, DocumentDepth previous) : IDisposable {
        public DocumentDepth Height => (budget.m_peak - baseline);
        public void Dispose() => budget.Observe(depth: previous);
    }

    // Re-asks a kept read at the active depths where the read originally took place.
    internal AtDepth AtOffset(DocumentDepth offset) {
        var scope = new AtDepth(budget: this, previous: m_depth);

        m_depth += offset;
        return scope;
    }

    internal readonly struct AtDepth(DocumentEvaluationBudget budget, DocumentDepth previous) : IDisposable {
        public void Dispose() => budget.m_depth = previous;
    }

    /// <summary>Checks and charges a collection before constructing it.</summary>
    /// <param name="count">The requested number of elements.</param>
    /// <param name="span">The source collection.</param>
    public void Collection(long count, SourceSpan span) {
        if (
            (count < 0) ||
            (count > CollectionLimit)
        ) {
            throw new DocumentEvaluationException(
                $"A compile-time collection contains at most {CollectionLimit} elements.",
                span
            );
        }
        Spend(
            count: count,
            span: span
        );
    }
    /// <summary>Copies a borrowed value into owned output, charging every copied node and string as it is copied.</summary>
    /// <param name="value">The borrowed value.</param>
    /// <param name="span">The expression requesting a copy.</param>
    /// <returns>An independently owned JSON value.</returns>
    /// <remarks>One walk charges, copies and carries each string's <see cref="NoteWrittenBeside"/> record, charging each
    /// node as <see cref="Measure"/> counts it, so a value costs the same and is refused alike either way.</remarks>
    public JsonNode? Copy(JsonNode? value, SourceSpan span) => CopyCharged(
        depth: 0,
        node: value,
        span: span
    );
    /// <summary>Takes a value into output: an owned one as it stands (<see cref="Adopt"/>), a borrowed one as a copy
    /// (<see cref="Copy"/>). The one door through which an evaluated value enters a container.</summary>
    /// <param name="value">The value.</param>
    /// <param name="owned">Whether nothing but the caller holds <paramref name="value"/> or any node beneath it.</param>
    /// <param name="span">The expression that produced it.</param>
    /// <returns>The value to place, charged the same whichever way it came.</returns>
    public JsonNode? Take(JsonNode? value, bool owned, SourceSpan span) => (owned
        ? Adopt(span: span, value: value)
        : Copy(span: span, value: value)
    );
    /// <summary>Records the directory of the source whose literal produced a string node, so the record follows the
    /// node and every copy <see cref="Copy"/> makes of it, whatever expression carries it.</summary>
    /// <param name="value">The string node, as the evaluation produced it.</param>
    /// <param name="directory">The full path of the writing source's directory.</param>
    public void NoteWrittenBeside(JsonValue value, string directory) {
        ArgumentNullException.ThrowIfNull(argument: value);
        ArgumentNullException.ThrowIfNull(argument: directory);

        (m_writtenBeside ??= new(comparer: ReferenceEqualityComparer.Instance))[value] = directory;
    }
    /// <summary>Returns the directory recorded for a node by <see cref="NoteWrittenBeside"/>, carried through copies.</summary>
    /// <param name="value">The node.</param>
    /// <param name="directory">The recorded directory, or empty when none is recorded.</param>
    /// <returns><see langword="true"/> when a directory is recorded for <paramref name="value"/>.</returns>
    public bool TryGetWrittenBeside(JsonNode? value, out string directory) {
        directory = string.Empty;

        if ((value is null) || (m_writtenBeside is null) || !m_writtenBeside.TryGetValue(key: value, value: out var recorded)) {
            return false;
        }
        directory = recorded;
        return true;
    }
    /// <summary>Takes a value the evaluation built itself into output, charging it exactly as <see cref="Copy"/>
    /// charges a borrowed one.</summary>
    /// <param name="value">A value no binding, cache or other container holds.</param>
    /// <param name="span">The expression that built it.</param>
    /// <returns><paramref name="value"/> itself.</returns>
    /// <remarks>A value reaches output either way at the same cost to the budget, so whether it had to be copied
    /// never changes what a compilation is allowed to produce.</remarks>
    public JsonNode? Adopt(JsonNode? value, SourceSpan span) {
        Spend(
            charge: Measure(value: value),
            span: span
        );
        return value;
    }
    /// <summary>Returns what taking <paramref name="value"/> into output charges (<see cref="Adopt"/>), without charging
    /// it: one unit a node, and a unit a character of every member name and string. A value derived once and placed in
    /// many compilations is measured once, and each compilation spends the measure
    /// (<see cref="Spend(DocumentCharge, SourceSpan)"/>) rather than walking the value again.</summary>
    /// <param name="value">The value; it is read, and nothing beneath a level at <see cref="DepthLimit"/> is.</param>
    /// <returns>The charge.</returns>
    public static DocumentCharge Measure(JsonNode? value) {
        var work = 0L;
        var depth = MeasureNode(depth: 0, node: value, work: ref work);

        return new DocumentCharge(Depth: depth, Work: work);
    }
    /// <summary>Charges what placing a measured value costs (<see cref="Measure"/>), as <see cref="Adopt"/> charges the
    /// value itself.</summary>
    /// <param name="charge">The measure.</param>
    /// <param name="span">The expression that places the value.</param>
    /// <exception cref="DocumentEvaluationException">The value nests <see cref="DepthLimit"/> levels or deeper, or its
    /// work exceeds what the compilation has left.</exception>
    public void Spend(DocumentCharge charge, SourceSpan span) {
        if (charge.Depth >= DepthLimit) {
            throw new DocumentEvaluationException(
                "Generated JSON exceeds 64 levels of nesting.",
                span
            );
        }
        Spend(
            count: charge.Work,
            span: span
        );
    }
    // A node's work and everything beneath it, added to `work`; returns the deepest level reached, descending no level at
    // the limit, since such a value is refused whatever lies under it.
    private static int MeasureNode(JsonNode? node, int depth, ref long work) {
        work += 1;
        if (depth >= DepthLimit) {
            return depth;
        }
        var deepest = depth;

        switch (node) {
            case JsonArray array:
                for (var index = 0; (index < array.Count); index++) {
                    deepest = Math.Max(val1: deepest, val2: MeasureNode(depth: (depth + 1), node: array[index], work: ref work));
                }
                break;
            case JsonObject obj:
                for (var index = 0; (index < obj.Count); index++) {
                    var pair = obj.GetAt(index: index);

                    work += pair.Key.Length;
                    deepest = Math.Max(val1: deepest, val2: MeasureNode(depth: (depth + 1), node: pair.Value, work: ref work));
                }
                break;
            case JsonValue scalar:
                work += TextLength(scalar: scalar);
                break;
        }
        return deepest;
    }

    // Charges one node before anything beneath it, as Measure counts it.
    private void ChargeNode(int depth, SourceSpan span) {
        if (depth >= DepthLimit) {
            throw new DocumentEvaluationException(
                "Generated JSON exceeds 64 levels of nesting.",
                span
            );
        }
        Spend(
            count: 1,
            span: span
        );
    }
    private void ChargeText(JsonValue scalar, SourceSpan span) => Spend(
        count: TextLength(scalar: scalar),
        span: span
    );
    // A string's length, and zero for any other scalar: asking a number for text boxes it, so only a value that is
    // text is asked.
    private static int TextLength(JsonValue scalar) => (((scalar.GetValueKind() == JsonValueKind.String) && scalar.TryGetValue<string>(value: out var text))
        ? text.Length
        : 0);
    // Charge and copy in one walk: each node is charged before it is copied and before anything beneath it.
    private JsonNode? CopyCharged(JsonNode? node, int depth, SourceSpan span) {
        ChargeNode(depth: depth, span: span);
        switch (node) {
            case JsonArray array: {
                    var items = new JsonNode?[array.Count];

                    for (var index = 0; (index < items.Length); index++) {
                        items[index] = CopyCharged(
                            depth: (depth + 1),
                            node: array[index],
                            span: span
                        );
                    }
                    return ((array.Options is { } options) ? new JsonArray(options: options, items: items) : new JsonArray(items: items));
                }
            case JsonObject obj: {
                    var copy = new JsonObject(options: obj.Options);

                    for (var index = 0; (index < obj.Count); index++) {
                        var pair = obj.GetAt(index: index);

                        Spend(
                            count: pair.Key.Length,
                            span: span
                        );
                        copy.Add(
                            propertyName: pair.Key,
                            value: CopyCharged(
                                depth: (depth + 1),
                                node: pair.Value,
                                span: span
                            )
                        );
                    }
                    return copy;
                }
            case JsonValue scalar: {
                    ChargeText(scalar: scalar, span: span);
                    var copy = scalar.DeepClone();

                    if ((m_writtenBeside is not null) && m_writtenBeside.TryGetValue(key: scalar, value: out var directory)) {
                        m_writtenBeside[copy] = directory;
                    }
                    return copy;
                }
            default:
                return null;
        }
    }

    /// <summary>Charges one evaluation step and checks the compiling thread's stack.</summary>
    /// <param name="span">The evaluated source.</param>
    public void Step(SourceSpan span) {
        Spend(
            count: 1,
            span: span
        );
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
    }
    /// <summary>Enters recursive evaluation with a bound independent of the runtime's stack probe.</summary>
    /// <param name="span">The evaluated source.</param>
    /// <returns>A scope that releases the level when disposed.</returns>
    public DepthScope Enter(SourceSpan span) {
        return EnterEvaluation(span: span, charge: true);
    }
    internal DepthScope EnterEvaluation(SourceSpan span, bool charge) {
        if (charge) { Step(span: span); }
        // Mono AOT probes the linear-memory C stack, which is separate from the Wasm execution stack.
        // https://github.com/dotnet/runtime/blob/v11.0.0/docs/design/mono/wasm-aot.md#gc-support
        if (m_depth.Evaluation >= Puck.State.ExpressionSpelling.MaxNesting) {
            throw new DocumentEvaluationException(
                $"Evaluation nests at most {Puck.State.ExpressionSpelling.MaxNesting} levels deep; split the expression into bindings.",
                span
            );
        }
        m_depth = m_depth with { Evaluation = (m_depth.Evaluation + 1) };
        Observe(depth: m_depth);
        return new DepthScope(budget: this, evaluation: true);
    }
    /// <summary>Enters one expansion of a template, loop, or conditional.</summary>
    /// <param name="span">The expanding call.</param>
    /// <param name="label">Optional description of this expansion frame, included in the backtrace if depth is exceeded.</param>
    /// <param name="sourcePath">The source file owning <paramref name="span"/>, or <see langword="null"/> for the root.</param>
    /// <returns>A scope that releases the level when disposed.</returns>
    public DepthScope Expand(SourceSpan span, string? label = null, string? sourcePath = null) {
        Step(span: span);

        return Enter(label: label, level: null, sourcePath: sourcePath, span: span);
    }
    /// <summary>Enters one template or module expansion, held until the returned scope is disposed.</summary>
    /// <param name="level">The expansion, which the statements it produces carry.</param>
    /// <returns>A scope that releases the level when disposed.</returns>
    internal DepthScope Expand(ExpansionLevel level) {
        Step(span: level.Span);

        return Enter(label: level.Label, level: level, sourcePath: level.SourcePath, span: level.Span);
    }
    private void CheckExpansion(SourceSpan span) {
        if (m_depth.Expansion >= DepthLimit) {
            throw new DocumentEvaluationException(
                $"Templates, modules, loops and conditionals nest at most {DepthLimit} expansions deep; check for a template or module that expands itself.",
                span
            ) {
                Related = BuildExpansionChain(),
            };
        }
    }
    /// <summary>Re-enters an expansion's level at the current depth when lowering the statements it produced.</summary>
    /// <param name="level">The expansion.</param>
    /// <returns>A scope that releases the level when disposed, or one that does nothing when the expansion still holds
    /// its level.</returns>
    internal DepthScope Resume(ExpansionLevel level) => (level.Held
        ? default
        : Enter(label: level.Label, level: level, sourcePath: level.SourcePath, span: level.Span)
    );
    private DepthScope Enter(string? label, ExpansionLevel? level, string? sourcePath, SourceSpan span) {
        CheckExpansion(span: span);
        m_depth = m_depth with { Expansion = (m_depth.Expansion + 1) };
        Observe(depth: m_depth);
        var tracked = (label is not null);

        if (tracked) {
            m_expansionFrames.Add(item: (sourcePath, span, label!));
        }
        if (level is not null) { level.Held = true; }

        return new DepthScope(budget: this, evaluation: false, level: level, tracked: tracked);
    }

    private DiagnosticRelated? BuildExpansionChain() {
        const int MaxReportedFrames = 12;
        DiagnosticRelated? chain = null;
        var start = Math.Max(val1: 0, val2: (m_expansionFrames.Count - MaxReportedFrames));

        for (var index = start; (index < m_expansionFrames.Count); index++) {
            var frame = m_expansionFrames[index];

            chain = new DiagnosticRelated(
                Message: frame.Label,
                Next: chain,
                SourcePath: frame.SourcePath,
                Span: frame.Span
            );
        }

        return chain;
    }

    /// <summary>One active evaluation or expansion level.</summary>
    public readonly struct DepthScope : IDisposable {
        private readonly DocumentEvaluationBudget m_budget;
        private readonly bool m_evaluation;
        private readonly bool m_tracked;
        private readonly ExpansionLevel? m_level;

        /// <summary>Gets the template or module expansion this scope holds, or <see langword="null"/> for any other level.</summary>
        internal ExpansionLevel? Level => m_level;

        internal DepthScope(DocumentEvaluationBudget budget, bool evaluation, bool tracked = false, ExpansionLevel? level = null) =>
            (m_budget, m_evaluation, m_tracked, m_level) = (budget, evaluation, tracked, level);

        /// <summary>Leaves the active level. A default scope holds none and leaves nothing.</summary>
        public void Dispose() {
            if (m_budget is null) { return; }
            if (m_level is not null) { m_level.Held = false; }
            if (m_evaluation) {
                m_budget.m_depth = m_budget.m_depth with { Evaluation = (m_budget.m_depth.Evaluation - 1) };
            } else {
                m_budget.m_depth = m_budget.m_depth with { Expansion = (m_budget.m_depth.Expansion - 1) };
                if (m_tracked && (m_budget.m_expansionFrames.Count > 0)) {
                    m_budget.m_expansionFrames.RemoveAt(index: (m_budget.m_expansionFrames.Count - 1));
                }
            }
        }
    }

    /// <summary>Enters a binding at its reader's active depths and measures the binding's additional height.</summary>
    /// <param name="span">The binding's source.</param>
    /// <param name="name">The binding's name in the diagnostic chain.</param>
    /// <returns>The binding level and its measured height.</returns>
    internal Detached Detach(SourceSpan span, string name) {
        if (m_depth.Bindings >= BindingDepthLimit) {
            throw new DocumentEvaluationException(
                $"Bindings nest at most {BindingDepthLimit} evaluations deep. Shorten this chain: {BindingChain()} -> {name}.",
                span
            );
        }
        var measured = MeasureHeight();
        m_depth = m_depth with { Bindings = (m_depth.Bindings + 1) };
        Observe(depth: m_depth);
        m_bindingNames.Add(item: name);
        return new Detached(budget: this, measured: measured);
    }
    private string BindingChain() => string.Join(separator: " -> ", values: m_bindingNames);
    /// <summary>Charges bounded work before allocating or expanding it.</summary>
    /// <param name="count">The nonnegative work count.</param>
    /// <param name="span">The source responsible for the work.</param>
    /// <exception cref="DocumentEvaluationException">The compilation has exhausted its budget.</exception>
    public void Spend(long count, SourceSpan span) {
        CancellationToken.ThrowIfCancellationRequested();
        if (
            (count < 0) ||
            (count > (WorkLimit - m_work))
        ) {
            throw new DocumentEvaluationException(
                "The compilation exceeds its work budget; split the generated data into smaller documents.",
                span
            );
        }
        m_work += ((int)count);
    }

    /// <summary>A binding's evaluation begun by <see cref="Detach"/>.</summary>
    internal readonly struct Detached(DocumentEvaluationBudget budget, PeakScope measured) : IDisposable {
        internal DocumentDepth Height => measured.Height;

        /// <summary>Restores the reader's depths and peaks.</summary>
        public void Dispose() {
            budget.m_depth = budget.m_depth with { Bindings = (budget.m_depth.Bindings - 1) };
            budget.m_bindingNames.RemoveAt(index: (budget.m_bindingNames.Count - 1));
            measured.Dispose();
        }
    }
}

/// <summary>What placing one value in a compilation's output charges its budget
/// (<see cref="DocumentEvaluationBudget.Measure"/>).</summary>
/// <param name="Work">The work units: one a node, and one a character of every member name and string.</param>
/// <param name="Depth">The deepest level the value nests to, its own level being zero.</param>
public readonly record struct DocumentCharge(long Work, int Depth);
/// <summary>The refusal a read of a <see cref="DocumentScope.BindRefused"/> binding's value reports.</summary>
/// <param name="Code">The diagnostic code.</param>
/// <param name="Message">The refusal, naming the spellings that do read.</param>
public sealed record DocumentBindingRefusal(string Code, string Message);
/// <summary>A source-located refusal that stops an unsafe or undefined evaluation.</summary>
public sealed class DocumentEvaluationException : Exception {
    /// <summary>Gets the diagnostic code.</summary>
    public string Code { get; }
    /// <summary>Gets the source of the refusal.</summary>
    public SourceSpan Span { get; }
    /// <summary>Gets the source file that owns <see cref="Span"/> when it differs from the compilation root.</summary>
    public string? SourcePath { get; init; }
    /// <summary>Gets an optional related use-site location.</summary>
    public DiagnosticRelated? Related { get; init; }
    /// <summary>Gets whether <see cref="SourcePath"/> has already been explicitly attributed (including to the root
    /// when <see cref="SourcePath"/> is <see langword="null"/>), so enclosing library scopes will not overwrite it.</summary>
    public bool SourceAttributed { get; init; }
    /// <summary>Gets whether the refusal is arithmetic with no real value (a zero divisor, a whole result past signed
    /// 64 bits, a result outside the finite range). A <c>let</c> of arithmetic that has none holds no value rather than
    /// being refused where it is declared: a place of a kind folds its expression in that kind, and a read of its value
    /// is refused where it is read.</summary>
    public bool NoValue { get; init; }

    /// <summary>Creates an evaluation refusal.</summary>
    /// <param name="message">The actionable diagnostic.</param>
    /// <param name="span">The responsible source.</param>
    /// <param name="code">The diagnostic code; a work-limit refusal by default.</param>
    public DocumentEvaluationException(string message, SourceSpan span, string code = PuckDiagnosticCodes.EvaluationLimit) : base(message) {
        Span = span;
        Code = code;
    }

    /// <summary>Returns a copy attributed to <paramref name="sourcePath"/>, preserving the original span and message.</summary>
    public DocumentEvaluationException WithSource(string? sourcePath, DiagnosticRelated? related = null) => new(
        code: Code,
        message: Message,
        span: Span
    ) {
        NoValue = NoValue,
        Related = (Related ?? related),
        SourceAttributed = true,
        SourcePath = sourcePath,
    };
    /// <summary>Converts this exception into a <see cref="Diagnostic"/> preserving its source attribution.</summary>
    public Diagnostic ToDiagnostic() => (Diagnostic.Error(
        code: Code,
        message: Message,
        span: Span
    ) with {
        Related = Related,
        SourcePath = SourcePath,
    });
}
