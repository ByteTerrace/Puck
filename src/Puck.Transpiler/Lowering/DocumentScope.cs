using System.Collections.Immutable;
using Puck.Assets;
using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Units;

namespace Puck.Transpiler.Lowering;

/// <summary>Schema-owned value semantics, field dimensions and call argument names used by generic lowering.</summary>
public interface IDocumentVocabulary {
    /// <summary>Optionally lowers a schema-owned value before compile-time evaluation, including nested properties.</summary>
    /// <param name="expression">The authored value.</param>
    /// <param name="scope">The active lexical scope.</param>
    /// <param name="fieldKey">The destination field.</param>
    /// <param name="value">The schema's JSON representation.</param>
    /// <returns>Whether this vocabulary owns the field's value semantics.</returns>
    /// <remarks>The vocabulary records inputs and effects through the scope, even when it answers
    /// <see langword="false"/>.</remarks>
    bool TryLowerValue(ExpressionNode expression, DocumentScope scope, string? fieldKey, out DocumentValue? value) {
        value = null;
        return false;
    }
    /// <summary>Returns whether <see cref="TryLowerValue"/> may lower a value no schema position governs differently by
    /// the field it fills: a binding's value is kept once for every field this answers <see langword="false"/> for, and
    /// once for each field this answers <see langword="true"/> for.</summary>
    /// <param name="fieldKey">The field.</param>
    /// <returns><see langword="true"/> when the field's name can change a value lowered for it.</returns>
    bool LowersByField(string fieldKey) => false;

    /// <summary>Gets the runtime inputs a shade template's body reads by their qualified names (such as
    /// <c>light.cosine</c> or <c>ink.under</c>). Inside a shade template's body a read of one of these names is that
    /// input, whatever a document binds under its head, as the vocabulary's shade lowering reads it, so
    /// <see cref="Ast.SyntaxScopes.Binds"/> reports each as a name the body binds. Empty for a vocabulary with no shade
    /// programs.</summary>
    IReadOnlySet<string> ShadeInputs => System.Collections.Frozen.FrozenSet<string>.Empty;
    /// <summary>Gets whether specialized lowering records its inputs and effects for kept evaluations.</summary>
    bool RecordsValues => false;

    /// <summary>Returns the physical unit contract of <paramref name="memberName"/> on <paramref name="context"/>:
    /// <see langword="null"/> when the position carries no schema unit contract (such as a plain compile-time
    /// <c>let</c> object), <see cref="FieldUnit.RefuseUnits"/> when the destination admits no unit suffix, or a
    /// dimensioned <see cref="FieldUnit"/> when the destination takes a physical quantity.</summary>
    /// <param name="context">The position of the object or call holding the member, or <see langword="null"/>.</param>
    /// <param name="memberName">The member's name, or <see langword="null"/>.</param>
    /// <param name="scope">The active lowering scope.</param>
    /// <returns>The destination's unit contract, or <see langword="null"/> when none applies.</returns>
    FieldUnit? ClassifyDestination(object? context, string? memberName, DocumentScope scope) => null;
    /// <summary>Refines a container's position using a lowered member value (for example, recording which clock a
    /// keyed object or block names so its <c>keys</c> know the unit of <c>at</c>).</summary>
    /// <param name="context">The current container position.</param>
    /// <param name="memberName">The member just lowered.</param>
    /// <param name="value">The member's lowered value.</param>
    /// <param name="scope">The active lowering scope.</param>
    /// <returns>The refined container position.</returns>
    object? RefineContext(object? context, string memberName, DocumentValue? value, DocumentScope scope) => context;
    /// <summary>Returns the JSON key a call's positional argument fills.</summary>
    /// <param name="callName">The call's name as written.</param>
    /// <param name="positionalIndex">The argument's 0-based position.</param>
    /// <returns>The key, or <see langword="null"/> to fall back to the positional <c>arg&lt;n&gt;</c> spelling.</returns>
    string? NameCallArgument(string callName, int positionalIndex);
    /// <summary>Returns whether a declaration statement of <paramref name="keyword"/> writes
    /// <paramref name="modifier"/> bare — as a flag with no argument list, the way a <c>table</c> writes
    /// <c>evicts</c>.</summary>
    /// <param name="keyword">The declaration's opening keyword as written (<c>table</c>, <c>slot</c>,
    /// <c>pile</c>, <c>grid</c>).</param>
    /// <param name="modifier">The bare identifier read where a <c>name(args)</c> modifier could stand.</param>
    /// <returns><c>true</c> when the modifier belongs to that declaration and is written without arguments.</returns>
    /// <remarks>An identifier not followed by <c>(</c> otherwise belongs to whatever statement comes next, so
    /// answering <c>false</c> leaves the cursor rewound past it.</remarks>
    bool IsBareModifier(string keyword, string modifier) => false;
    /// <summary>Returns how a call's argument is written: bare, or as quoted text.</summary>
    /// <param name="callName">The call's name as written.</param>
    /// <param name="argumentName">The argument's resolved name.</param>
    /// <returns>The argument's form, or <see cref="DocumentValueForm.Unclassified"/> when the vocabulary holds no
    /// opinion and the value is read as an ordinary compile-time expression.</returns>
    /// <remarks>The parser asks this, and it has no position to offer; lowering asks
    /// <see cref="ClassifyMember"/> with the position it has reached.</remarks>
    DocumentValueForm ClassifyArgument(string callName, string argumentName) => this.ClassifyMember(
        context: this.CallContext(callName: callName, context: null),
        memberName: argumentName
    );
    /// <summary>Returns the position a call's arguments fill: the vocabulary's own token for the shape the call
    /// names, read from <paramref name="context"/> where the call stands in a position that narrows it.</summary>
    /// <param name="context">The position the call itself fills, or <see langword="null"/> when unknown.</param>
    /// <param name="callName">The call's name as written.</param>
    /// <returns>The position, or <see langword="null"/> when the vocabulary does not own the call at this position.</returns>
    /// <remarks>A declared arm at a known position takes precedence over a compile-time builtin of the same name.
    /// Do not return an arm from an unrelated position when <paramref name="context"/> is known.</remarks>
    object? CallContext(object? context, string callName) => null;
    /// <summary>Returns whether a call's name is one of the vocabulary's document arms at any position: what lowering
    /// asks of a call that is no compile-time function before it builds the call as an arm.</summary>
    /// <param name="callName">The call's name as written.</param>
    /// <returns><see langword="false"/> only when the vocabulary knows its arms and none carries the name, which lowering
    /// refuses at the call as an unknown compile-time function (<c>PUCK041</c>); <see langword="true"/> otherwise,
    /// including for a vocabulary that declares no arm table.</returns>
    bool NamesArm(string callName) => true;
    /// <summary>Returns the position a member's value fills, with a list reduced to its element.</summary>
    /// <param name="context">The position of the object or call holding the member.</param>
    /// <param name="memberName">The member's name.</param>
    /// <returns>The position, or <see langword="null"/> when the vocabulary does not know the member.</returns>
    object? MemberContext(object? context, string memberName) => null;
    /// <summary>Returns how a member's value is written: bare, or as quoted text.</summary>
    /// <param name="context">The position of the object or call holding the member.</param>
    /// <param name="memberName">The member's name.</param>
    /// <returns>The member's form, or <see cref="DocumentValueForm.Unclassified"/>.</returns>
    DocumentValueForm ClassifyMember(object? context, string memberName) => DocumentValueForm.Unclassified;
    /// <summary>Returns whether a bare word is one of the words a <see cref="DocumentValueForm.Choice"/> member
    /// admits. Such a word is the value itself, never a read of a compile-time binding that shares its name.</summary>
    /// <param name="context">The position of the object or call holding the member.</param>
    /// <param name="memberName">The member's name.</param>
    /// <param name="word">The bare word.</param>
    /// <returns><c>true</c> when the word is one of the member's choices.</returns>
    bool IsChoiceWord(object? context, string memberName, string word) => false;
    /// <summary>Observes a string a literal or an interpolated string produced, as it is produced, in the scope
    /// that evaluated it: a binding's value in the scope that binds it (a <c>let</c>'s own, a module argument's call
    /// site), anything else where it is written. A vocabulary that must know which source wrote a value, whatever
    /// expression later carries it, records the node here; the node is the one every borrowed read returns.</summary>
    /// <param name="value">The produced string node.</param>
    /// <param name="scope">The scope that evaluated the literal.</param>
    void NoteWrittenString(DocumentPrimitive value, DocumentScope scope) { }
    /// <summary>Materializes a computed member value in its document representation after evaluation.</summary>
    /// <param name="value">The owned, lowered value, including results of interpolation or bindings.</param>
    /// <param name="form">The member's classified form.</param>
    /// <param name="scope">The active scope, positioned at the member's value type.</param>
    /// <returns>The document value. The default leaves it unchanged.</returns>
    DocumentValue? NormalizeMemberValue(DocumentValue? value, DocumentValueForm form, DocumentScope scope) => value;
    /// <summary>Resolves what an <c>import</c> names beside the importing source. A name is either a module library,
    /// a <c>.puck</c> source that emits no document, whose <c>let</c> and template declarations the import brings
    /// into the importer's compile; or a document, which the importer's own document composes in at load. Which one
    /// is the named file's own to say, never the import's spelling.</summary>
    /// <param name="directory">The full path of the importing source's directory.</param>
    /// <param name="name">The imported name as written, carrying no file suffix.</param>
    /// <param name="path">The resolved file, including the source path when its parse failed.</param>
    /// <param name="library">Whether the resolved file is a module library.</param>
    /// <param name="reason">The named refusal when the name names nothing this vocabulary can read, or empty.</param>
    /// <returns><see langword="true"/> when the name resolves. The default reads <paramref name="name"/> as the
    /// library <c>&lt;name&gt;.puck</c>, since a vocabulary without documents composes none.</returns>
    bool TryResolveImport(string directory, string name, out string? path, out bool library, out string reason) {
        var candidate = Path.GetFullPath(path: Path.Combine(
            path1: directory,
            path2: (name + ".puck")
        ));

        library = CompileInputs.Exists(path: candidate);
        path = (library ? candidate : null);
        reason = (library
            ? string.Empty
            : DiagnosticText.Compose(
                fix: $"Check the name and that the file exists beside the importing source; import names the file without its extension, such as import \"{name}\"",
                problem: $"The imported module '{name}' could not be found at '{candidate}'"
            )
        );

        return library;
    }
    /// <summary>Checks the export requirements of a module argument whose defaults can instantiate it.</summary>
    bool ModuleExports(string name, IReadOnlyList<string> required, SourceSpan span, DocumentScope scope) => (required.Count == 0);
}
/// <summary>How the value of a call argument is written in source.</summary>
/// <remarks>A bare form is written without quotes and is never a string literal; <see cref="Text"/> is always a
/// string literal and never a bare word. The two never overlap, so an argument has one spelling.</remarks>
public enum DocumentValueForm {
    /// <summary>The vocabulary holds no opinion: a number, a flag, an array, an object, or a call it does not own.</summary>
    Unclassified,
    /// <summary>A reference to a declared name, written bare; a name computed at compile time is an interpolated
    /// string.</summary>
    Name,
    /// <summary>A cell key, written bare in the key grammar.</summary>
    Key,
    /// <summary>A value expression, written bare in the operand grammar.</summary>
    Expression,
    /// <summary>One word of a closed vocabulary, written bare.</summary>
    Choice,
    /// <summary>Free text, written as a string literal.</summary>
    Text,
}
/// <summary>One lowering pass's carried state: the constants and templates in scope, where diagnostics and source
/// spans go, and the document vocabulary answering the schema-specific questions.</summary>
public sealed partial class DocumentScope {
    /// <summary>Creates the root scope of a lowering pass.</summary>
    /// <param name="vocabulary">The document vocabulary being lowered against.</param>
    /// <param name="basePath">The base directory relative asset paths resolve against, or <see langword="null"/>.</param>
    /// <param name="constants">The <c>let</c> bindings in scope, copied into the scope's own; none when null.</param>
    /// <param name="templates">The <c>template</c> declarations in scope; a fresh dictionary when null.</param>
    /// <param name="sourceMap">The JSON-pointer-to-span map to fill, or <see langword="null"/> to record none.</param>
    /// <param name="diagnostics">The bag refusals are reported into; a fresh bag when null.</param>
    /// <param name="schema">The document's declared schema, or <see langword="null"/>.</param>
    /// <param name="currentPointer">The JSON pointer lowering is currently positioned at.</param>
    /// <param name="annotations">The annotations carried across child scopes; fresh ones when <see langword="null"/>.</param>
    public DocumentScope(
        IDocumentVocabulary vocabulary,
        string? basePath = null,
        IEnumerable<KeyValuePair<string, ExpressionNode>>? constants = null,
        Dictionary<string, TemplateNode>? templates = null,
        SourceMap? sourceMap = null,
        DiagnosticBag? diagnostics = null,
        string? schema = null,
        string currentPointer = "",
        DocumentAnnotations? annotations = null
    ) : this(
        annotations: (annotations ?? new()),
        arguments: new(),
        basePath: basePath,
        budget: new(),
        constants: new DocumentBindings<ExpressionNode>().With(bindings: (constants ?? [])).AsDocumentLevel(),
        currentPointer: currentPointer,
        diagnostics: (diagnostics ?? new DiagnosticBag()),
        evaluating: new(comparer: StringComparer.Ordinal),
        locals: DocumentBindings<DocumentValue?>.Empty,
        schema: schema,
        sourceMap: sourceMap,
        sourcePath: null,
        templates: (templates ?? []),
        templateScopes: new(comparer: StringComparer.Ordinal),
        values: new(),
        vocabulary: vocabulary
    ) {
    }

    // Every derived scope names each piece of state it shares and each it starts fresh, and allocates nothing else:
    // a lambda application and a loop iteration each derive one, so a derivation that built state only to replace
    // it would pay for that on every element of every collection a document folds.
    private DocumentScope(
        IDocumentVocabulary vocabulary,
        string? basePath,
        DocumentBindings<ExpressionNode> constants,
        Dictionary<string, TemplateNode> templates,
        SourceMap? sourceMap,
        string? sourcePath,
        DiagnosticBag diagnostics,
        string? schema,
        string currentPointer,
        DocumentAnnotations annotations,
        DocumentBindings<DocumentValue?> locals,
        DocumentEvaluationBudget budget,
        DocumentBindingMemo values,
        DocumentBindings<(DocumentScope Scope, IReadOnlyList<string>? RequiredExports, DocumentByNeed? TemplateBinding)> arguments,
        Dictionary<string, DocumentScope> templateScopes,
        HashSet<string> evaluating
    ) {
        Vocabulary = vocabulary;
        BasePath = basePath;
        Constants = constants;
        Templates = templates;
        SourceMap = sourceMap;
        SourcePath = sourcePath;
        Diagnostics = diagnostics;
        Schema = schema;
        CurrentPointer = currentPointer;
        Annotations = annotations;
        Locals = locals;
        Budget = budget;
        m_values = values;
        m_arguments = arguments;
        m_templateScopes = templateScopes;
        m_evaluating = evaluating;
    }

    /// <summary>Gets the document vocabulary being lowered against.</summary>
    public IDocumentVocabulary Vocabulary { get; }
    /// <summary>Gets the base directory relative asset paths resolve against.</summary>
    public string? BasePath { get; }
    /// <summary>Gets the <c>let</c> bindings in scope.</summary>
    public DocumentBindings<ExpressionNode> Constants { get; }
    /// <summary>Gets the <c>template</c> declarations in scope.</summary>
    public Dictionary<string, TemplateNode> Templates { get; }
    /// <summary>Gets the JSON-pointer-to-span map being filled, or <see langword="null"/>.</summary>
    public SourceMap? SourceMap { get; }
    /// <summary>Gets the defining source file for syntax evaluated in this lexical scope, or <see langword="null"/> for the compilation root.</summary>
    public string? SourcePath { get; }
    /// <summary>Gets the bag refusals are reported into.</summary>
    public DiagnosticBag Diagnostics { get; }
    /// <summary>Gets the document's declared schema.</summary>
    public string? Schema { get; }
    /// <summary>Gets or sets the JSON pointer lowering is currently positioned at.</summary>
    public string CurrentPointer { get; set; }
    /// <summary>Gets the lambda parameters bound in this scope, as already-lowered values.</summary>
    /// <remarks>Separate from <see cref="Constants"/> because a bound value is a JSON node, not an expression that
    /// could be lowered again; a local shadows a constant of the same name.</remarks>
    public DocumentBindings<DocumentValue?> Locals { get; }
    /// <summary>Gets the lowering's annotations this scope shares: its state outside the document's bindings, read and
    /// written only through a <see cref="DocumentAnnotation{T}"/> or a <see cref="DocumentCatalog"/>.</summary>
    public DocumentAnnotations Annotations { get; }

    // The constants a vocabulary bound only to refuse every read of their value, each to its refusal. Keyed by the
    // bound node, so a refusal follows the binding into every scope that shares the constants.
    [SideTable(reason: "records the refusal a vocabulary bound to each constant")]
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ExpressionNode, DocumentBindingRefusal> RefusedBindings = new();

    // Each binding's value by the expression bound, the destination unit contract it lowered for and, where the field's
    // name can change the value (MemoField), the field, memoized on the scope that owns it (MemoFor), shared with every
    // scope derived without a fresh memo.
    private readonly DocumentBindingMemo m_values;

    // The field a binding's memo entry is kept under. A binding evaluates at no schema position, so its value depends on
    // the field it is read for only through the destination's unit contract, which the memo key holds beside this, and
    // through a vocabulary that lowers by the field's name (IDocumentVocabulary.LowersByField). Every other read (in a
    // field, in a function's argument position, in an interpolation's hole) reads one value, kept under no field, so a
    // let read in a palette, a text run and a function's argument is evaluated once. A dimension's refusal is judged
    // where the binding is read (DocumentLowering.Evaluate checks the reading expression in its own field), so the reads
    // the memo answers are judged as before.
    private string? MemoField(string? fieldKey) => (((fieldKey is not null) && Vocabulary.LowersByField(fieldKey: fieldKey)) ? fieldKey : FieldIndependent);

    private const string FieldIndependent = "$value";

    private readonly DocumentBindings<(DocumentScope Scope, IReadOnlyList<string>? RequiredExports, DocumentByNeed? TemplateBinding)> m_arguments;
    private readonly Dictionary<string, DocumentScope> m_templateScopes;
    private readonly HashSet<string> m_evaluating;

    /// <summary>Gets the work budget shared by every scope of this compilation.</summary>
    public DocumentEvaluationBudget Budget { get; init; }

    // Whether this scope's names resolve in the document's own constants: a document-level declaration's scope, whose
    // evaluation a later compile may be served (DocumentKeptEvaluations).
    internal bool ReadsDocumentConstants => Constants.IsDocumentLevel;

    /// <summary>Binds <paramref name="name"/> to a constant whose value no read may take: a name the vocabulary knows
    /// but cannot give one value, such as a bare enum member two enums declare. The name still reads as bound, so a
    /// position that takes a name keeps its spelling and it never falls through to a row; a position that takes its
    /// value reports <see cref="TryGetRefusedBinding"/>'s refusal where the name is read.</summary>
    /// <param name="name">The bare name.</param>
    /// <param name="code">The diagnostic code a read reports.</param>
    /// <param name="message">The refusal, naming the spellings that do read.</param>
    /// <returns>The bound node, which identifies the refused binding.</returns>
    public ExpressionNode BindRefused(string name, string code, string message) {
        var node = new LiteralExpressionNode(Value: null);

        RefusedBindings.AddOrUpdate(
            key: node,
            value: new DocumentBindingRefusal(
                Code: code,
                Message: message
            )
        );
        Constants[name] = node;

        return node;
    }
    /// <summary>Reports a read of <paramref name="name"/>'s value at <paramref name="span"/> when the name is bound by
    /// <see cref="BindRefused"/>, once per read however often lowering evaluates it.</summary>
    /// <param name="name">The bare name read.</param>
    /// <param name="span">The source that reads it.</param>
    /// <returns><see langword="true"/> when the read is refused; the caller then writes a placeholder, never the
    /// binding's value.</returns>
    public bool TryRefuseRead(string name, SourceSpan span) {
        if (!TryGetRefusedBinding(
            name: name,
            refusal: out var refusal
        )) {
            return false;
        }
        Diagnostics.ReportError(
            code: refusal.Code,
            message: refusal.Message,
            span: span
        );

        return true;
    }
    /// <summary>Returns the refusal a read of <paramref name="name"/>'s value reports, when the name is bound by
    /// <see cref="BindRefused"/> and no local shadows it.</summary>
    /// <param name="name">The bare name.</param>
    /// <param name="refusal">The refusal, on success.</param>
    /// <returns><see langword="true"/> when reading the name's value is refused.</returns>
    public bool TryGetRefusedBinding(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out DocumentBindingRefusal? refusal) {
        refusal = null;

        return (
            !Locals.ContainsKey(key: name) &&
            Constants.TryGetValue(
                key: name,
                value: out var expression
            ) &&
            RefusedBindings.TryGetValue(
                key: expression,
                value: out refusal
            )
        );
    }

    [SideTable(reason: "records the definition path each let constant was bound from")]
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ExpressionNode, string> ConstantSources = new();

    /// <summary>Returns the source an imported <c>let</c>'s value was written in.</summary>
    /// <param name="value">The let's value expression.</param>
    /// <returns>The defining source path, or <see langword="null"/> for a let this source declares.</returns>
    public static string? DefinitionPathOf(ExpressionNode value) => (ConstantSources.TryGetValue(key: value, value: out var path) ? path : null);

    // Whether a bound expression is a binding no read may take the value of (BindRefused).
    internal static bool IsRefusedBinding(ExpressionNode expression) => RefusedBindings.TryGetValue(key: expression, value: out _);
    internal void BindArgument(string name, ExpressionNode expression, DocumentScope caller, IReadOnlyList<string>? requiredExports = null, long? templateBoundAt = null) {
        Constants[name] = expression;
        m_arguments[name] = (caller, requiredExports, ((templateBoundAt is { } at) ? new DocumentByNeed(boundAt: at) : null));
    }

    /// <summary>Binds a generated constant in its declaring scope so every derived reader shares its evaluation.</summary>
    public void BindConstant(string name, ExpressionNode expression) =>
        BindArgument(name: name, expression: expression, caller: ForConstant());
    /// <summary>Resolves a template name, recording the declaration for a kept evaluation's proof.</summary>
    public bool TryTemplate(string name, out TemplateNode template) {
        var found = Templates.TryGetValue(key: name, value: out template!);

        DocumentKeptEvaluations.NoteTemplate(name: name, scope: this, template: template);
        return found;
    }
    /// <summary>Returns the export requirements a module-valued parameter must satisfy when instantiated.</summary>
    public IReadOnlyList<string> RequiredModuleExports(string name) =>
        (m_arguments.TryGetValue(key: name, value: out var binding) ? (binding.RequiredExports ?? []) : []);
    /// <summary>Reads a deferred binding together with its lexical scope, for vocabulary compilers that lower
    /// expressions rather than evaluate document values. Locals still take precedence at the caller.</summary>
    public bool TryGetExpression(string name, out ExpressionNode? expression, out DocumentScope lexical) {
        lexical = LexicalScopeOf(name: name);
        return Constants.TryGetValue(key: name, value: out expression);
    }

    internal bool TryGetDimensionSource(string name, out ExpressionNode? expression, out DocumentScope lexical, out DocumentByNeed? binding) {
        var hasArgument = m_arguments.TryGetValue(key: name, value: out var argument);

        lexical = (hasArgument ? argument.Scope : ForConstant());
        var found = Constants.TryGetValue(key: name, value: out expression);

        binding = (argument.TemplateBinding ?? (found ? DocumentLowering.ByNeedOf(expression: expression!) : null));
        return found;
    }
    internal DocumentScope TemplateDefinitionScope(string name) => m_templateScopes.GetValueOrDefault(
        defaultValue: this,
        key: name
    );

    /// <summary>Reads a lexical binding's value as the binding holds it, without copying it: for a check or a read
    /// (its kind, its text, its key), never for output. <see cref="TryLowerBinding"/> answers a copy to place.</summary>
    /// <param name="name">The binding's name.</param>
    /// <param name="value">The borrowed value, which may be null; the binding keeps it, so it is never changed or
    /// placed in a container.</param>
    /// <param name="fieldKey">The destination field used to validate unit suffixes.</param>
    /// <returns>True when a local, template argument or constant bears the name.</returns>
    public bool TryReadBinding(string name, out DocumentValue? value, string? fieldKey = null) => TryEvaluateBinding(
        fieldKey: fieldKey,
        name: name,
        value: out value
    );

    // Evaluator-only borrowed values: never mutate or attach these nodes to an output container.
    internal bool TryEvaluateBinding(string name, string? fieldKey, out DocumentValue? value, DocumentKeptEvaluations.Selection? selection = null) =>
        TryEvaluateBinding(fieldKey: fieldKey, name: name, noValue: out _, selection: selection, value: out value);
    // A let of arithmetic with no real value (DocumentEvaluationException.NoValue) holds none: it answers false, as a
    // name with no value, and `noValue` says why, so the one place that reads a value as a number (an identifier's
    // evaluation) refuses it where it is read. A place of a kind reads the let's expression instead
    // (DocumentLowering.ClosedArithmetic) and folds it in that kind; nothing else is refused, so an unused one is not
    // an error.
    internal bool TryEvaluateBinding(string name, string? fieldKey, out DocumentValue? value, out DocumentEvaluationException? noValue, DocumentKeptEvaluations.Selection? selection = null) {
        noValue = null;
        if (Locals.TryGetValue(
            key: name,
            value: out value
        )) {
            return true;
        }
        if (!Constants.TryGetValue(
            key: name,
            serial: out var serial,
            value: out var expression
        )) {
            // The language's named constants sit outside every scope, so a binding of the same name hides one.
            if (DocumentBuiltins.NamedConstants.TryGetValue(key: name, value: out var named)) {
                value = DocumentPrimitive.Create(value: named);
                return true;
            }
            return false;
        }
        var hasArgument = m_arguments.TryGetValue(key: name, value: out var argument);
        var lexical = (hasArgument ? argument.Scope : ForConstant());
        var byNeed = DocumentLowering.ByNeedOf(expression: expression);
        var memo = MemoFor(byNeed: byNeed, lexical: lexical);
        var destination = DocumentDimensions.DestinationOf(fieldKey: fieldKey, scope: this);
        var key = new DocumentBindingKey(Expression: expression, Field: MemoField(fieldKey: fieldKey), Destination: destination);

        if (!memo.TryGetValue(key: key, value: out var cached) || !Budget.ReadHeight(height: cached.Height)) {
            var arithmetic = DocumentLowering.CarriesArithmetic(expression: expression);
            var outer = HoldsNoValue;
            // A by-need value's door would judge this read; the read is noted here instead (ReadByNeed).
            var announced = ((byNeed is not null) ? DocumentKeptEvaluations.Announce(binding: byNeed) : null);
            DocumentDepth height = default;

            // A let written as a `map` begins its kept closing (WrittenBinding) as its value is evaluated, so the value's
            // evaluation lists the elements a place of a kind closes (DocumentBuiltins.Map).
            if ((fieldKey is null) && (byNeed is null) && (argument.TemplateBinding is null) && lexical.Locals.IsEmpty && (expression is CallExpressionNode { Name: "map" }) &&
                !DocumentKeptEvaluations.RecordsMadeSince(serial: serial)) {
                _ = lexical.m_values.Written(expression: expression, name: name, scope: lexical, serial: serial);
            }
            HoldsNoValue = arithmetic;
            try {
                value = EvaluateBinding(expression: expression, fieldKey: fieldKey, height: out height, lexical: lexical, name: name, templateBinding: argument.TemplateBinding);
            } catch (DocumentEvaluationException fault) when ((fault.NoValue && arithmetic)) {
                value = DocumentPrimitive.Create(value: 0L);
                NoValues.AddOrUpdate(key: value, value: fault);
            } finally {
                HoldsNoValue = outer;
                if (byNeed is not null) { DocumentKeptEvaluations.Restore(outer: announced); }
            }
            cached = new(Height: height, Node: value);
            memo.Set(key: key, value: cached);
        }
        value = cached.Node;
        if ((value is not null) && NoValues.TryGetValue(key: value, value: out noValue)) {
            // Nothing is read that a later compile could stand on, so whatever is being recorded is not kept.
            if (DocumentKeptEvaluations.Recording) { DocumentKeptEvaluations.Taint(); }
            value = null;
            return false;
        }
        if (DocumentKeptEvaluations.Recording) {
            if ((byNeed ?? argument.TemplateBinding) is { } deferred) {
                DocumentKeptEvaluations.ReadByNeed(binding: deferred, field: fieldKey, name: name, position: null, value: cached);
            } else {
                DocumentKeptEvaluations.NoteValue(field: fieldKey, name: name, position: null, selection: selection, serial: serial, value: cached);
            }
        }
        return true;
    }

    /// <summary>Gets whether the innermost binding being evaluated on this thread is a let of arithmetic, which holds
    /// arithmetic with no real value as its value's absence: a refusal of such arithmetic is thrown
    /// (<see cref="DocumentEvaluationException.NoValue"/>) for the binding to hold, rather than reported where it
    /// stands.</summary>
    [field: ThreadStatic]
    internal static bool HoldsNoValue { get; private set; }

    // The memo entries of lets of arithmetic with no real value, each to why it has none.
    [SideTable(reason: "marks the memo entries of lets whose arithmetic has no real value")]
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DocumentValue, DocumentEvaluationException> NoValues = new();

    // A closure is built at the start of the method that declares what it captures, so each binding's guarded
    // evaluation is its own method: the closure is built for a binding evaluated, never for a read of a local or the
    // memo. A binding's value is data until something uses it, and it is kept across uses, so it is evaluated at no
    // position: what it holds is classified where it lands, never where it was first read, and it maps nothing under the
    // value of the reader that happened to read it first.
    private DocumentValue? EvaluateBinding(string name, ExpressionNode expression, string? fieldKey, DocumentScope lexical, DocumentByNeed? templateBinding, out DocumentDepth height) =>
        Guarded(evaluate: static (evaluation, _) => {
            using var cleared = DocumentLowering.ClearValueLocation(scope: evaluation.Scope);

            return DocumentKeptEvaluations.Binding(
                expression: evaluation.Expression,
                fieldKey: evaluation.Field,
                lexical: evaluation.Scope,
                position: null,
                positioned: false
            );
        }, evaluation: (Expression: expression, Field: fieldKey, Scope: lexical), expression: expression, lexical: lexical, name: name, templateBinding: templateBinding, height: out height);
    private DocumentValue? LowerBindingAt(string name, ExpressionNode expression, string? fieldKey, object position, DocumentScope lexical, DocumentByNeed? templateBinding, out DocumentDepth height) =>
        Guarded(evaluate: static (evaluation, _) => DocumentKeptEvaluations.Binding(
            expression: evaluation.Expression,
            fieldKey: evaluation.Field,
            lexical: evaluation.Scope,
            position: evaluation.Position,
            positioned: true
        ), evaluation: (Expression: expression, Field: fieldKey, Scope: lexical, Position: position), expression: expression, lexical: lexical, name: name, templateBinding: templateBinding, height: out height);

    /// <summary>Lowers a <c>let</c> holding a record at the position it lands in, as the record written there would
    /// lower: its closed words read as that position's words, never as a name some other declaration binds.</summary>
    /// <param name="name">The let's name.</param>
    /// <param name="fieldKey">The destination field used to validate units.</param>
    /// <param name="position">The position, in the vocabulary's own terms.</param>
    /// <param name="value">The value, shared with the memo that holds it.</param>
    /// <returns><see langword="true"/> when the name is a let and no local shadows it.</returns>
    /// <exception cref="DocumentEvaluationException">The let refers to itself.</exception>
    public bool TryLowerBindingAt(string name, string? fieldKey, object position, out DocumentValue? value) {
        var found = TryLowerBindingAtHeld(fieldKey: fieldKey, name: name, position: position, value: out var lowered);

        value = lowered;
        return found;
    }

    // TryLowerBindingAt's lowered value as the memo holds it, never placed: what a kept evaluation's proof reads.
    internal bool TryLowerBindingAtHeld(string name, string? fieldKey, object position, out DocumentValue? value) {
        value = null;
        if (Locals.ContainsKey(key: name) || !Constants.TryGetValue(key: name, serial: out var serial, value: out var expression)) {
            return false;
        }
        // Lowered once per position, so a let read in many places refuses a misspelling once, against its own source.
        var hasArgument = m_arguments.TryGetValue(key: name, value: out var argument);
        var lexical = (hasArgument ? argument.Scope : ForConstant());
        var byNeed = DocumentLowering.ByNeedOf(expression: expression);
        var memo = MemoFor(byNeed: byNeed, lexical: lexical);
        var destination = DocumentDimensions.DestinationOf(fieldKey: fieldKey, scope: this);
        var key = new DocumentBindingKey(Destination: destination, Expression: expression, Field: fieldKey, Position: position);

        if (!memo.TryGetValue(key: key, value: out var cached) || !Budget.ReadHeight(height: cached.Height)) {
            var announced = ((byNeed is not null) ? DocumentKeptEvaluations.Announce(binding: byNeed) : null);

            try {
                var node = LowerBindingAt(expression: expression, fieldKey: fieldKey, lexical: lexical, name: name, position: position, templateBinding: argument.TemplateBinding, height: out var height);

                cached = new(Height: height, Node: node);
                memo.Set(key: key, value: cached);
            } finally {
                if (byNeed is not null) { DocumentKeptEvaluations.Restore(outer: announced); }
            }
        }
        value = cached.Node;
        if (DocumentKeptEvaluations.Recording) {
            if ((byNeed ?? argument.TemplateBinding) is { } deferred) {
                DocumentKeptEvaluations.ReadByNeed(binding: deferred, field: fieldKey, name: name, position: position, value: cached);
            } else {
                DocumentKeptEvaluations.NoteValue(field: fieldKey, name: name, position: position, serial: serial, value: cached);
            }
        }
        return true;
    }

    // The element of a kept closing whose own scope this is (DocumentWritten.Scope), or null for any other scope. Set once,
    // by the closing that made the scope for that element; a scope derived from this one is not the element's.
    internal DocumentWritten? Written { get; set; }

    // The kept closing of the `let` a name reads (DocumentWritten), from the memo its value is kept in (MemoFor), or null
    // when a local hides the name or it is no such let. A binding bound by need (a template's argument, a let a template
    // body declares) is null: its reads are judged at its own door (DocumentKeptEvaluations.ReadByNeed), which a kept
    // program does not pass, so it is closed where it is read; so is a binding an evaluation being recorded made itself.
    internal DocumentWritten? WrittenBinding(string name) {
        if (Locals.ContainsKey(key: name) || !Constants.TryGetValue(key: name, serial: out var serial, value: out var expression)) {
            return null;
        }
        var hasArgument = m_arguments.TryGetValue(key: name, value: out var argument);
        var lexical = (hasArgument ? argument.Scope : ForConstant());

        return (((argument.TemplateBinding is null) && (DocumentLowering.ByNeedOf(expression: expression) is null) && lexical.Locals.IsEmpty &&
            !DocumentKeptEvaluations.RecordsMadeSince(serial: serial))
            ? lexical.m_values.Written(expression: expression, name: name, scope: lexical, serial: serial)
            : null);
    }
    // The kept closing of the let `expression` is the expression of, when this scope is one that let evaluates in and the
    // closing has begun (WrittenBinding), or null.
    internal DocumentWritten? WrittenOf(ExpressionNode expression) => (Locals.IsEmpty ? m_values.WrittenOf(expression: expression) : null);

    // The scope a binding evaluates in: the caller's for a template argument, the declaring scope for a `let`, and a
    // locals-free view of this one for any other constant.
    private DocumentScope LexicalScopeOf(string name) => (m_arguments.TryGetValue(key: name, value: out var binding) ? binding.Scope : ForConstant());
    // The one guarded evaluation of a binding: a binding that refers to itself is refused, and a refusal is attributed
    // to the source that wrote the binding, whose path `evaluate` is handed.
    private TResult Guarded<TEvaluation, TResult>(string name, ExpressionNode expression, DocumentScope lexical, Func<TEvaluation, string?, TResult> evaluate, TEvaluation evaluation, out DocumentDepth height, DocumentByNeed? templateBinding = null, bool readInPlace = false) {
        var bindingSourcePath = (lexical.SourcePath ?? DefinitionPathOf(value: expression));

        if (!m_evaluating.Add(item: name)) {
            throw new DocumentEvaluationException(message: $"The binding '{name}' refers to itself.", span: expression.Span, code: PuckDiagnosticCodes.InvalidValue) {
                SourceAttributed = true,
                SourcePath = bindingSourcePath,
            };
        }
        using var sourceScope = Diagnostics.EnterSource(sourcePath: bindingSourcePath);

        try {
            using var detached = Budget.Detach(name: name, span: expression.Span);
            // A binding's reader proves its value. For by-need values, the frames outside the call see the evaluation.
            using var binding = (readInPlace ? default : (((DocumentLowering.ByNeedOf(expression: expression) ?? templateBinding) is { } byNeed)
                ? DocumentKeptEvaluations.ByNeed(binding: byNeed, budget: Budget)
                : DocumentKeptEvaluations.Bind(budget: Budget)));

            try {
                return evaluate(arg1: evaluation, arg2: bindingSourcePath);
            } finally {
                height = detached.Height;
            }
        } catch (DocumentEvaluationException error) when (!error.SourceAttributed) {
            throw error.WithSource(sourcePath: bindingSourcePath);
        } finally {
            m_evaluating.Remove(item: name);
        }
    }
    // The memo a binding's value is kept in: the one of the scope it evaluates in when that scope binds no locals, so a
    // document `let` read inside a template is evaluated once for every call rather than once per call; otherwise this
    // reading scope's, which each template invocation starts afresh, so an argument evaluated in a caller holding loop
    // locals is kept only for the invocation it was bound to. A memoized value depends only on bindings its owning
    // scope holds fixed: a scope without locals reads nothing a loop or lambda binds, and its bindings are keyed by the
    // expression node, so a name another expression rebinds misses.
    // A value bound by need holds its own memo, so a read costs the same whichever scope reads it, which a kept call's
    // proof relies on: it reads the parameter in the call's body scope, where the body may have read it from a scope
    // derived from that one.
    private DocumentBindingMemo MemoFor(DocumentScope lexical, DocumentByNeed? byNeed) => ((byNeed is not null)
        ? byNeed.Values
        : (lexical.Locals.IsEmpty ? lexical.m_values : m_values)
    );

    /// <summary>Gets a scope for lowering a CONSTANT: the same constants, templates and annotations, with no locals in
    /// scope.</summary>
    /// <remarks>A <c>let</c> is a document-level value and cannot read a loop binding or a lambda parameter — which
    /// is both what a reader expects of it and what makes its lowered value safe to keep. It reads the same compile
    /// state (the catalogs, the document being built, the functions being expanded) whether its reader binds locals or
    /// not, since its value is memoized for every reader.</remarks>
    /// <returns>This scope when it already binds no locals, or a locals-free one.</returns>
    public DocumentScope ForConstant() => (Locals.IsEmpty
        ? this
        : new(
            annotations: Annotations,
            arguments: m_arguments,
            basePath: BasePath,
            budget: Budget,
            constants: Constants,
            currentPointer: CurrentPointer,
            diagnostics: Diagnostics,
            evaluating: m_evaluating,
            locals: DocumentBindings<DocumentValue?>.Empty,
            schema: Schema,
            sourceMap: SourceMap,
            sourcePath: SourcePath,
            templates: Templates,
            templateScopes: m_templateScopes,
            values: m_values,
            vocabulary: Vocabulary
        )
    );

    // The scope a constant declared in another file evaluates in: this scope's constants, arguments and caches, with
    // that file's directory as its base path and that file as its source path. One per defining file.
    private DocumentScope ConstantScopeBeside(string definitionPath, Dictionary<string, DocumentScope> scopes) {
        if (!scopes.TryGetValue(key: definitionPath, value: out var beside)) {
            var directory = Path.GetDirectoryName(path: definitionPath);

            beside = new(
                annotations: Annotations,
                arguments: m_arguments,
                basePath: (string.IsNullOrEmpty(value: directory) ? BasePath : directory),
                budget: Budget,
                constants: Constants,
                currentPointer: CurrentPointer,
                diagnostics: Diagnostics,
                evaluating: m_evaluating,
                locals: DocumentBindings<DocumentValue?>.Empty,
                schema: Schema,
                sourceMap: SourceMap,
                sourcePath: definitionPath,
                templates: Templates,
                templateScopes: m_templateScopes,
                values: m_values,
                vocabulary: Vocabulary
            );
            scopes[definitionPath] = beside;
        }

        return beside;
    }

    /// <summary>Indexes document-level declarations before either vocabulary emits rows.</summary>
    /// <param name="statements">The statements in this lexical document scope.</param>
    /// <param name="bound">An optional observer of the constants and templates that entered the scope.</param>
    public void IndexDeclarations(IReadOnlyList<StatementNode> statements, Action<StatementNode>? bound = null) =>
        IndexDeclarations(bound: bound, statements: statements, templateBoundAt: null);

    internal void IndexDeclarations(IReadOnlyList<StatementNode> statements, Action<StatementNode>? bound, long? templateBoundAt) {
        IndexStructuralNames(gates: DeclaredGates, pools: DeclaredPools, rows: DeclaredRows, statements: statements);
        IndexModuleInstances(statements: statements);
        // A `let` an imported file declares evaluates beside that file, so what it writes resolves where it was
        // written, as a module's body does.
        Dictionary<string, DocumentScope>? besideDefinitions = null;

        foreach (var statement in statements) {
            if (statement is LetNode let) {
                using var origin = ((let.DefinitionPath is { } path) ? Diagnostics.PushSource(sourcePath: path) : null);

                if (!Constants.TryAdd(
                    key: let.Name,
                    value: let.Value
                )) {
                    Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.DuplicateName,
                        message: DiagnosticText.Compose(
                            fix: "Rename or delete one of the two declarations; the first one stands",
                            problem: $"The constant '{let.Name}' is declared twice in one scope"
                        ),
                        span: let.Span
                    );
                } else {
                    bound?.Invoke(let);
                    if (let.DefinitionPath is { } definitionPath) { ConstantSources.AddOrUpdate(key: let.Value, value: definitionPath); }
                    m_arguments[let.Name] = (((let.DefinitionPath is { Length: > 0 } letSource)
                        ? ConstantScopeBeside(definitionPath: letSource, scopes: (besideDefinitions ??= new(comparer: StringComparer.Ordinal)))
                        : ForConstant()), null, ((templateBoundAt is { } at) ? new DocumentByNeed(boundAt: at) : null));
                }
            } else if (statement is TemplateNode template) {
                DocumentKeptEvaluations.Taint();
                using var origin = ((template.DefinitionPath is { } path) ? Diagnostics.PushSource(sourcePath: path) : null);

                if (!Templates.TryAdd(
                    key: template.Name,
                    value: template
                )) {
                    Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.DuplicateName,
                        message: DiagnosticText.Compose(
                            fix: "Rename or delete one of the two declarations; the first one stands",
                            problem: $"The template '{template.Name}' is declared twice in one scope"
                        ),
                        span: template.Span
                    );
                } else {
                    bound?.Invoke(template);
                    m_templateScopes[template.Name] = ForConstant();
                }
                if (template.Parameters.Select(selector: parameter => parameter.Name).Distinct(comparer: StringComparer.Ordinal).Count() != template.Parameters.Count) {
                    Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.DuplicateName,
                        message: DiagnosticText.Compose(
                            fix: "Give each parameter its own name",
                            problem: $"The template '{template.Name}' declares the same parameter name twice"
                        ),
                        span: template.Span
                    );
                }
            }
        }
    }

    /// <summary>Gets the names of the rows this scope's document declares (a pool and a gate is one too), as this scope
    /// reads and writes them.</summary>
    public DocumentCatalogView<bool> DeclaredRows => DocumentCatalog<bool>.Of(digest: DocumentNames.Digest, name: DeclaredRowsName, scope: this);
    /// <summary>Gets the names of the pools this scope's document declares, as this scope reads and writes them.</summary>
    public DocumentCatalogView<bool> DeclaredPools => DocumentCatalog<bool>.Of(digest: DocumentNames.Digest, name: DeclaredPoolsName, scope: this);
    /// <summary>Gets the names of the Bool rows this scope's document declares, which a gate parameter accepts, as this
    /// scope reads and writes them.</summary>
    public DocumentCatalogView<bool> DeclaredGates => DocumentCatalog<bool>.Of(digest: DocumentNames.Digest, name: DeclaredGatesName, scope: this);

    /// <summary>The name <see cref="DeclaredRows"/> is held under in a scope's annotations.</summary>
    public const string DeclaredRowsName = "DeclaredRows";
    /// <summary>The name <see cref="DeclaredPools"/> is held under in a scope's annotations.</summary>
    public const string DeclaredPoolsName = "DeclaredPools";
    /// <summary>The name <see cref="DeclaredGates"/> is held under in a scope's annotations.</summary>
    public const string DeclaredGatesName = "DeclaredGates";

    private static void IndexStructuralNames(IReadOnlyList<StatementNode> statements, DocumentCatalogView<bool> rows, DocumentCatalogView<bool> pools, DocumentCatalogView<bool> gates) {
        foreach (var statement in statements) {
            switch (statement) {
                case StatePoolDeclarationNode pool: pools.Add(item: pool.Name); rows.Add(item: pool.Name); break;
                case StatePairPoolDeclarationNode pool: pools.Add(item: pool.Name); rows.Add(item: pool.Name); break;
                // A computed name is known only once a lowering scope evaluates it, so the catalog holds written names.
                case StateTableDeclarationNode { NameExpression: null } row:
                    rows.Add(item: row.Name);
                    if ((row.Kind == "Bool") || ((row.Cells.Count > 0) && row.Cells.All(predicate: static cell => ((cell is StateCellEntryNode entry) && IsBoolean(value: entry.Value))))) { gates.Add(item: row.Name); }
                    break;
                case StateSlotDeclarationNode { NameExpression: null } row:
                    rows.Add(item: row.Name);
                    if ((row.Kind == "Bool") || IsBoolean(value: row.Value)) { gates.Add(item: row.Name); }
                    break;
                case StatePileDeclarationNode { NameExpression: null } row: rows.Add(item: row.Name); break;
                case StateGridDeclarationNode { NameExpression: null } row: rows.Add(item: row.Name); break;
                case BlockNode block: IndexStructuralNames(statements: block.Statements, rows: rows, pools: pools, gates: gates); break;
                case ForStatementNode loop: IndexStructuralNames(statements: loop.Body, rows: rows, pools: pools, gates: gates); break;
                case ConditionalStatementNode branch:
                    IndexStructuralNames(statements: branch.Then, rows: rows, pools: pools, gates: gates);
                    IndexStructuralNames(statements: (branch.Else ?? []), rows: rows, pools: pools, gates: gates);
                    break;
            }
        }

        static bool IsBoolean(ExpressionNode? value) => (value is LiteralExpressionNode { Value: bool });
    }

    /// <summary>Resolves a lexical binding to the value it places, charged as <see cref="DocumentEvaluationBudget.Take"/>
    /// charges it.</summary>
    /// <param name="name">The binding's name.</param>
    /// <param name="value">The resolved value, which may be null.</param>
    /// <param name="fieldKey">The destination field used to validate unit suffixes.</param>
    /// <returns>True when a local, template argument or constant bears the name.</returns>
    public bool TryLowerBinding(string name, out DocumentValue? value, string? fieldKey = null) {
        var found = TryEvaluateBinding(
            fieldKey: fieldKey,
            name: name,
            value: out value
        );

        value = Budget.Take(
            value: value,
            span: (Constants.TryGetValue(key: name, value: out var expression)
                ? expression.Span
                : new SourceSpan(Column: 1, Length: 1, Line: 1, Offset: 0))
        );
        return found;
    }
    /// <summary>Lowers a binding at its use site's document position without caching contextual output as data.</summary>
    /// <param name="name">The lexical binding's name.</param>
    /// <param name="fieldKey">The destination field used to validate units.</param>
    /// <param name="value">The value.</param>
    /// <returns>Whether a constant or template argument bears the name.</returns>
    /// <remarks>Constants and arguments keep their defining lexical environment. Only lowering annotations come
    /// from the use site, including its model position and active runtime bindings.</remarks>
    public bool TryLowerContextualBinding(string name, string? fieldKey, out DocumentValue? value) {
        value = null;
        if (Locals.ContainsKey(key: name) || !Constants.TryGetValue(key: name, value: out var expression)) {
            return false;
        }
        value = LowerContextualBinding(expression: expression, fieldKey: fieldKey, lexical: LexicalScopeOf(name: name), name: name);
        return true;
    }

    private DocumentValue? LowerContextualBinding(string name, ExpressionNode expression, string? fieldKey, DocumentScope lexical) =>
        Guarded(evaluate: (_, bindingSourcePath) => DocumentLowering.PlaceValue(expr: expression, fieldKey: fieldKey, scope: new DocumentScope(
            annotations: Annotations,
            arguments: lexical.m_arguments,
            basePath: lexical.BasePath,
            budget: Budget,
            constants: lexical.Constants,
            currentPointer: CurrentPointer,
            diagnostics: Diagnostics,
            evaluating: m_evaluating,
            locals: lexical.Locals,
            schema: Schema,
            sourceMap: SourceMap,
            sourcePath: bindingSourcePath,
            templates: lexical.Templates,
            templateScopes: lexical.m_templateScopes,
            values: lexical.m_values,
            vocabulary: Vocabulary
        )), evaluation: 0, expression: expression, lexical: lexical, name: name, height: out _, readInPlace: true);

    /// <summary>Creates a scope identical to this one but carrying a different constant set, for a template
    /// invocation's bound parameters.</summary>
    /// <param name="invocationConstants">The constants the nested scope sees and binds into, usually derived from
    /// <see cref="Constants"/> (<see cref="DocumentBindings{TValue}.Derive"/>).</param>
    /// <param name="annotations">An optional annotation set isolated to the invocation.</param>
    /// <param name="sourcePath">The source file that owns the template body, or <see langword="null"/> to inherit this scope's.</param>
    /// <param name="diagnostics">The bag to use when lowering a module to inspect its exports.</param>
    /// <returns>The nested scope, whose template arguments start as this scope's and change apart from them.</returns>
    public DocumentScope WithConstants(
        DocumentBindings<ExpressionNode> invocationConstants,
        DocumentAnnotations? annotations = null,
        string? sourcePath = null,
        DiagnosticBag? diagnostics = null
    ) => new(
        annotations: (annotations ?? Annotations),
        arguments: m_arguments.Derive(),
        basePath: BasePath,
        budget: Budget,
        constants: invocationConstants,
        currentPointer: CurrentPointer,
        diagnostics: (diagnostics ?? Diagnostics),
        evaluating: new(comparer: StringComparer.Ordinal),
        locals: DocumentBindings<DocumentValue?>.Empty,
        schema: Schema,
        sourceMap: SourceMap,
        sourcePath: (sourcePath ?? SourcePath),
        templates: (((diagnostics is not null) && !ReferenceEquals(objA: diagnostics, objB: Diagnostics)) ? new(dictionary: Templates, comparer: StringComparer.Ordinal) : Templates),
        templateScopes: (((diagnostics is not null) && !ReferenceEquals(objA: diagnostics, objB: Diagnostics)) ? new(dictionary: m_templateScopes, comparer: StringComparer.Ordinal) : m_templateScopes),
        values: new(),
        vocabulary: Vocabulary
    ) { ActiveTemplateParameters = ActiveTemplateParameters, Level = Level, OriginRelated = OriginRelated, RuleBinders = RuleBinders };
    /// <summary>Creates a scope whose relative paths resolve from a defining source directory.</summary>
    /// <param name="basePath">The defining source directory.</param>
    /// <returns>The rebased lexical scope.</returns>
    public DocumentScope WithBasePath(string? basePath) => new(
        annotations: Annotations,
        arguments: m_arguments.Derive(),
        basePath: basePath,
        budget: Budget,
        constants: Constants,
        currentPointer: CurrentPointer,
        diagnostics: Diagnostics,
        evaluating: new(comparer: StringComparer.Ordinal),
        locals: DocumentBindings<DocumentValue?>.Empty,
        schema: Schema,
        sourceMap: SourceMap,
        sourcePath: SourcePath,
        templates: Templates,
        templateScopes: m_templateScopes,
        values: new(),
        vocabulary: Vocabulary
    ) { ActiveTemplateParameters = ActiveTemplateParameters, Level = Level, OriginRelated = OriginRelated, RuleBinders = RuleBinders };
    /// <summary>Creates a scope identical to this one but carrying a different local set: the only locals a function's
    /// body sees, or another scope's locals carried over.</summary>
    /// <param name="lambdaLocals">The locals the nested scope sees.</param>
    /// <returns>The nested scope.</returns>
    public DocumentScope WithLocals(DocumentBindings<DocumentValue?> lambdaLocals) => Derive(activeTemplateParameters: ActiveTemplateParameters, locals: lambdaLocals, ruleBinders: RuleBinders);
    /// <summary>Creates a scope identical to this one that also binds one local over its own, for one application of a
    /// lambda, an iteration of a loop or a value <c>let</c>.</summary>
    /// <param name="name">The local's name, hiding a local or constant of the same name.</param>
    /// <param name="value">The local's already-lowered value.</param>
    /// <returns>The nested scope.</returns>
    public DocumentScope WithLocal(string name, DocumentValue? value) => WithLocals(lambdaLocals: Locals.With(name: name, value: value));
    /// <summary>Creates a scope identical to this one that also binds two locals over its own; the second wins when the
    /// names are the same.</summary>
    /// <param name="first">The first local's name.</param>
    /// <param name="firstValue">The first local's already-lowered value.</param>
    /// <param name="second">The second local's name.</param>
    /// <param name="secondValue">The second local's already-lowered value.</param>
    /// <returns>The nested scope.</returns>
    public DocumentScope WithLocals(string first, DocumentValue? firstValue, string second, DocumentValue? secondValue) => WithLocals(lambdaLocals: Locals.With(first: first, firstValue: firstValue, second: second, secondValue: secondValue));
    /// <summary>Creates a scope identical to this one that reports diagnostics into <paramref name="diagnostics"/>.</summary>
    /// <param name="diagnostics">The bag refusals are reported into.</param>
    /// <returns>The derived scope.</returns>
    public DocumentScope WithDiagnostics(DiagnosticBag diagnostics) => Derive(
        activeTemplateParameters: ActiveTemplateParameters,
        diagnostics: diagnostics,
        locals: Locals,
        ruleBinders: RuleBinders
    );

    private DocumentScope Derive(DocumentBindings<DocumentValue?> locals, IReadOnlySet<string> ruleBinders, IReadOnlySet<string> activeTemplateParameters, DiagnosticRelated? originRelated = null, bool overrideOriginRelated = false, DiagnosticBag? diagnostics = null, ExpansionLevel? level = null, bool overrideLevel = false) => new(
        annotations: Annotations,
        arguments: m_arguments,
        basePath: BasePath,
        budget: Budget,
        constants: Constants,
        currentPointer: CurrentPointer,
        diagnostics: (diagnostics ?? Diagnostics),
        evaluating: m_evaluating,
        locals: locals,
        schema: Schema,
        sourceMap: SourceMap,
        sourcePath: SourcePath,
        templates: Templates,
        templateScopes: m_templateScopes,
        values: m_values,
        vocabulary: Vocabulary
    ) { ActiveTemplateParameters = activeTemplateParameters, Level = (overrideLevel ? level : Level), OriginRelated = (overrideOriginRelated ? originRelated : OriginRelated), RuleBinders = ruleBinders };

    /// <summary>Gets the related diagnostic link pointing at the template call site that produced this scope, if any.</summary>
    public DiagnosticRelated? OriginRelated { get; private init; }

    /// <summary>Gets the template or module expansion whose statements lower under this scope, if any.</summary>
    internal ExpansionLevel? Level { get; private init; }

    /// <summary>Creates a scope identical to this one carrying <paramref name="level"/> as the expansion it lowers for.</summary>
    /// <param name="level">The expansion.</param>
    /// <returns>The nested scope.</returns>
    internal DocumentScope WithLevel(ExpansionLevel level) =>
        Derive(activeTemplateParameters: ActiveTemplateParameters, level: level, locals: Locals, overrideLevel: true, ruleBinders: RuleBinders);

    /// <summary>Creates a scope identical to this one carrying <paramref name="related"/> as its template expansion origin.</summary>
    /// <param name="related">The call-site diagnostic link, or <see langword="null"/>.</param>
    /// <returns>The nested scope.</returns>
    public DocumentScope WithOriginRelated(DiagnosticRelated? related) =>
        (ReferenceEquals(objA: OriginRelated, objB: related)
            ? this
            : Derive(activeTemplateParameters: ActiveTemplateParameters, locals: Locals, originRelated: related, overrideOriginRelated: true, ruleBinders: RuleBinders));
    /// <summary>Re-enters this scope's defining source, template expansion link and expansion level on
    /// <see cref="Diagnostics"/>, <see cref="SourceMap"/> and <see cref="Budget"/> while a previously expanded statement
    /// lowers, so it nests beneath the expansion that produced it.</summary>
    /// <returns>A guard that restores the enclosing source, origin and level on disposal.</returns>
    public OriginGuard EnterOrigin() => new(
        diagnostics: (((SourcePath is not null) || (OriginRelated is not null)) ? Diagnostics.PushSource(related: OriginRelated, sourcePath: SourcePath) : null),
        level: ((Level is { } level) ? Budget.Resume(level: level) : default),
        sourceMap: ((SourcePath is not null) ? SourceMap?.PushOrigin(sourcePath: SourcePath) : null)
    );

    /// <summary>Restores the ambient diagnostic source, source-map origin and expansion level entered by
    /// <see cref="EnterOrigin"/>.</summary>
    public readonly struct OriginGuard : IDisposable {
        private readonly IDisposable? m_diagnostics;
        private readonly DocumentEvaluationBudget.DepthScope m_level;
        private readonly IDisposable? m_sourceMap;

        internal OriginGuard(IDisposable? diagnostics, DocumentEvaluationBudget.DepthScope level, IDisposable? sourceMap) =>
            (m_diagnostics, m_level, m_sourceMap) = (diagnostics, level, sourceMap);

        /// <summary>Restores the enclosing origin.</summary>
        public void Dispose() {
            m_diagnostics?.Dispose();
            m_level.Dispose();
            m_sourceMap?.Dispose();
        }
    }

    /// <summary>Gets the parameter names of the template or module currently being expanded, or empty at document root.</summary>
    public IReadOnlySet<string> ActiveTemplateParameters { get; private init; } = System.Collections.Frozen.FrozenSet<string>.Empty;

    /// <summary>Creates a scope identical to this one carrying <paramref name="names"/> as its active template parameters.</summary>
    /// <param name="names">The active template parameter names.</param>
    /// <returns>The nested scope.</returns>
    public DocumentScope WithActiveTemplateParameters(IEnumerable<string> names) {
        ArgumentNullException.ThrowIfNull(argument: names);
        var set = new HashSet<string>(collection: names, comparer: StringComparer.Ordinal);

        return (((set.Count == 0) && (ActiveTemplateParameters.Count == 0))
            ? this
            : Derive(activeTemplateParameters: set, locals: Locals, ruleBinders: RuleBinders));
    }

    /// <summary>Gets the names a rule body's expansion binds above the rule's own locals: a spliced rule template's
    /// parameters and a compile-time <c>for</c>'s variables. Inside a rule they are the inner
    /// bindings, so such a name reads its binding even where one of the rule's locals has the same name; empty
    /// outside a rule body's expansion.</summary>
    public IReadOnlySet<string> RuleBinders { get; private init; } = System.Collections.Frozen.FrozenSet<string>.Empty;

    /// <summary>Creates a scope identical to this one that also binds <paramref name="names"/> above the rule's
    /// locals (<see cref="RuleBinders"/>).</summary>
    /// <param name="names">The names the expansion binds.</param>
    /// <returns>This scope when <paramref name="names"/> adds nothing; otherwise the nested scope.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="names"/> is <see langword="null"/>.</exception>
    public DocumentScope WithRuleBinders(IEnumerable<string> names) {
        ArgumentNullException.ThrowIfNull(argument: names);
        var binders = new HashSet<string>(collection: RuleBinders, comparer: StringComparer.Ordinal);

        binders.UnionWith(other: names);
        return ((binders.Count == RuleBinders.Count) ? this : Derive(activeTemplateParameters: ActiveTemplateParameters, locals: Locals, ruleBinders: binders));
    }
}
/// <summary>JSON helpers every lowering pass needs and none should restate.</summary>
public static class JsonNodeExtensions {
    /// <summary>Reads a JSON string, returning null for a missing member or any other kind of value.</summary>
    public static string? StringValue(JsonNode? node) => (((node is JsonValue value) && value.TryGetValue<string>(value: out var text)) ? text : null);
    /// <summary>Appends a node to an array, keeping a null as a JSON null rather than refusing it.</summary>
    /// <param name="array">The array to append to.</param>
    /// <param name="item">The node, which may be null.</param>
    public static void AppendNode(this JsonArray array, JsonNode? item) {
        ArgumentNullException.ThrowIfNull(array);

        ((IList<JsonNode?>)array).Add(item: item);
    }
}
