using Puck.Transpiler.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Puck.Transpiler.Lowering;

/// <summary>Shared limits for one compilation, including nested bindings, templates and collection operations.</summary>
public sealed class DocumentEvaluationBudget {
    /// <summary>The maximum elements in one compile-time collection.</summary>
    public const int CollectionLimit = 1_000_000;
    /// <summary>The maximum simultaneously active template expansions within one binding's evaluation
    /// (<see cref="Detach"/>): what stops a template that expands itself, the one construct that may recur. A function,
    /// a lambda and a binding never recur (each refuses a reach of itself by name), so evaluating them spends none of
    /// it, however deep their inlined bodies nest; the thread's stack, which every evaluation shares, is guarded apart
    /// from it (<see cref="Step"/>).</summary>
    public const int DepthLimit = 64;
    /// <summary>The maximum source or generated string length in characters.</summary>
    public const int TextLimit = 4_000_000;
    /// <summary>The maximum evaluated nodes and generated collection elements in one compilation. A world composed of
    /// modules expands them in one compilation, where the same content split into documents would compile in several,
    /// so the limit holds a whole building of modules (the debug world's gallery spends about half of it) and stops only a
    /// runaway generation.</summary>
    public const int WorkLimit = 64_000_000;

    private int m_depth;
    private int m_evaluationDepth;
    private int m_frameBase;
    private int m_work;
    private readonly List<(string? SourcePath, SourceSpan Span, string Label)> m_expansionFrames = [];
    // Each string node a vocabulary recorded as written beside a directory, keyed weakly by reference, so a record
    // follows the node through every copy this budget makes and never keeps a discarded node alive.
    [SideTable(reason: "records the directory each node was written beside, carried through copies")]
    private System.Runtime.CompilerServices.ConditionalWeakTable<JsonNode, string>? m_writtenBeside;

    /// <summary>Gets the cancellation signal shared by all evaluations in this compilation.</summary>
    public CancellationToken CancellationToken { get; init; }
    /// <summary>Gets the work units charged so far, of the <see cref="WorkLimit"/> a compilation may spend.</summary>
    public int Work => m_work;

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
    /// <remarks>One walk charges, copies and carries each string's <see cref="NoteWrittenBeside"/> record, visiting the
    /// nodes in the order <see cref="Adopt"/> charges them, so a refusal names the same node either way.</remarks>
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

        (m_writtenBeside ??= new()).AddOrUpdate(key: value, value: directory);
    }
    /// <summary>Returns the directory recorded for a node by <see cref="NoteWrittenBeside"/>, carried through copies.</summary>
    /// <param name="value">The node.</param>
    /// <param name="directory">The recorded directory, or empty when none is recorded.</param>
    /// <returns><see langword="true"/> when a directory is recorded for <paramref name="value"/>.</returns>
    public bool TryGetWrittenBeside(JsonNode? value, out string directory) {
        directory = string.Empty;

        return ((value is not null) && (m_writtenBeside?.TryGetValue(key: value, value: out directory!) == true));
    }
    /// <summary>Takes a value the evaluation built itself into output, charging it exactly as <see cref="Copy"/>
    /// charges a borrowed one.</summary>
    /// <param name="value">A value no binding, cache or other container holds.</param>
    /// <param name="span">The expression that built it.</param>
    /// <returns><paramref name="value"/> itself.</returns>
    /// <remarks>A value reaches output either way at the same cost to the budget, so whether it had to be copied
    /// never changes what a compilation is allowed to produce.</remarks>
    public JsonNode? Adopt(JsonNode? value, SourceSpan span) {
        Charge(
            depth: 0,
            node: value,
            span: span
        );
        return value;
    }

    // Charges one node before anything beneath it: the order Charge and CopyCharged share.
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
    private void Charge(JsonNode? node, int depth, SourceSpan span) {
        ChargeNode(depth: depth, span: span);
        switch (node) {
            case JsonArray array:
                for (var index = 0; (index < array.Count); index++) {
                    Charge(
                        depth: (depth + 1),
                        node: array[index],
                        span: span
                    );
                }
                break;
            case JsonObject obj:
                for (var index = 0; (index < obj.Count); index++) {
                    var pair = obj.GetAt(index: index);

                    Spend(
                        count: pair.Key.Length,
                        span: span
                    );
                    Charge(
                        depth: (depth + 1),
                        node: pair.Value,
                        span: span
                    );
                }
                break;
            case JsonValue scalar:
                ChargeText(scalar: scalar, span: span);
                break;
        }
    }
    // Asking a number for text boxes it, so only a value that is text is asked.
    private void ChargeText(JsonValue scalar, SourceSpan span) {
        if ((scalar.GetValueKind() == JsonValueKind.String) && scalar.TryGetValue<string>(value: out var text)) {
            Spend(
                count: text.Length,
                span: span
            );
        }
    }
    // Charge and copy in one walk: each node is charged before it is copied and before anything beneath it, so the
    // charges and any refusal fall exactly where Charge's would.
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
                        m_writtenBeside.AddOrUpdate(key: copy, value: directory);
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
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()) {
            throw new DocumentEvaluationException(
                "Evaluation nests deeper than the compiling thread's stack holds; check for recursive bindings or templates.",
                span
            );
        }
    }
    /// <summary>Enters recursive evaluation with a bound independent of the runtime's stack probe.</summary>
    /// <param name="span">The evaluated source.</param>
    /// <returns>A scope that releases the level when disposed.</returns>
    public DepthScope Enter(SourceSpan span) {
        Step(span: span);
        // Mono AOT probes the linear-memory C stack, which is separate from the Wasm execution stack.
        // https://github.com/dotnet/runtime/blob/v11.0.0/docs/design/mono/wasm-aot.md#gc-support
        if (m_evaluationDepth >= Puck.State.ExpressionSpelling.MaxNesting) {
            throw new DocumentEvaluationException(
                $"Evaluation nests at most {Puck.State.ExpressionSpelling.MaxNesting} levels deep; split the expression into bindings.",
                span
            );
        }
        ++m_evaluationDepth;
        return new DepthScope(budget: this, evaluation: true);
    }
    /// <summary>Enters one expansion of a template, loop, or conditional.</summary>
    /// <param name="span">The expanding call.</param>
    /// <param name="label">Optional description of this expansion frame, included in the backtrace if depth is exceeded.</param>
    /// <param name="sourcePath">The source file owning <paramref name="span"/>, or <see langword="null"/> for the root.</param>
    /// <returns>A scope that releases the level when disposed.</returns>
    public DepthScope Expand(SourceSpan span, string? label = null, string? sourcePath = null) {
        Step(span: span);
        if (m_depth >= DepthLimit) {
            throw new DocumentEvaluationException(
                $"Templates, loops and conditionals nest at most {DepthLimit} expansions deep; check for a template that expands itself.",
                span
            ) {
                Related = BuildExpansionChain(),
            };
        }
        ++m_depth;
        var tracked = (label is not null);

        if (tracked) {
            m_expansionFrames.Add(item: (sourcePath, span, label!));
        }
        return new DepthScope(budget: this, evaluation: false, tracked: tracked);
    }

    private DiagnosticRelated? BuildExpansionChain() {
        const int MaxReportedFrames = 12;
        DiagnosticRelated? chain = null;
        var start = Math.Max(val1: m_frameBase, val2: (m_expansionFrames.Count - MaxReportedFrames));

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

        internal DepthScope(DocumentEvaluationBudget budget, bool evaluation, bool tracked = false) =>
            (m_budget, m_evaluation, m_tracked) = (budget, evaluation, tracked);

        /// <summary>Leaves the active level.</summary>
        public void Dispose() {
            if (m_evaluation) {
                --m_budget.m_evaluationDepth;
            } else {
                --m_budget.m_depth;
                if (m_tracked && (m_budget.m_expansionFrames.Count > 0)) {
                    m_budget.m_expansionFrames.RemoveAt(index: (m_budget.m_expansionFrames.Count - 1));
                }
            }
        }
    }

    /// <summary>Starts a binding's evaluation at depth zero, restoring the reader's depth when disposed. A binding is
    /// evaluated once, wherever it is first read, so its value and whether it compiles must not depend on how deep that
    /// read sits; a binding that reads itself is refused by name, and the stack by <see cref="Step"/>.</summary>
    /// <returns>The reader's depth, restored on dispose.</returns>
    public Detached Detach() {
        var outer = m_depth;
        var outerFrameBase = m_frameBase;

        m_depth = 0;
        m_frameBase = m_expansionFrames.Count;
        return new Detached(budget: this, outer: outer, outerFrameBase: outerFrameBase);
    }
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
    public readonly struct Detached : IDisposable {
        private readonly DocumentEvaluationBudget m_budget;
        private readonly int m_outer;
        private readonly int m_outerFrameBase;

        internal Detached(DocumentEvaluationBudget budget, int outer, int outerFrameBase) =>
            (m_budget, m_outer, m_outerFrameBase) = (budget, outer, outerFrameBase);

        /// <summary>Restores the reader's depth.</summary>
        public void Dispose() {
            m_budget.m_depth = m_outer;
            m_budget.m_frameBase = m_outerFrameBase;
        }
    }
}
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
