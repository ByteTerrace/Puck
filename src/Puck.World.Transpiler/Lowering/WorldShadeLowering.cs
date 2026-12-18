using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Assets;
using Puck.Assets.Documents;
using Puck.SignedDistance;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Formatting;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Rewriting;
using Puck.World.Authoring;
using Puck.Maths;
using Puck.State;

namespace Puck.World.Transpiler.Lowering;

// Shade uses the shared parser, lexical bindings, template argument binding, function recursion guard and for
// expansion. This vocabulary only assigns meanings to stamp reads, runtime slots and phase output assignments.
internal sealed class WorldShadeLowering {
    // Both stand in a tree as leaves: a bound source is lowered under the scope it carries, never where it stands.
    // A value lowered lazily where it is read, as if at the place it was bound: `Expanding` holds the functions being
    // expanded at that place (DocumentLowering.ExpandAsBound).
    private sealed record Bound(ExpressionNode Source, DocumentScope Scope) : DocumentBoundExpression(Source, Scope) {
        public Dictionary<SdfShadeType, SdfShadeExpression> Values { get; } = [];
        public SyntaxNode[] Expanding { get; } = DocumentLowering.ExpandingFunctions(scope: Scope);
    }
    private sealed record Runtime(string Parameter) : ExpressionNode {
        public override IReadOnlyList<SyntaxNode> Children() => [];
        public override SyntaxNode MapChildren(ISyntaxMap map) => this;
    }
    // A gradient's height function's parameter: the point the compiler differentiates the height along.
    private sealed record Variable : ExpressionNode {
        public override IReadOnlyList<SyntaxNode> Children() => [];
        public override SyntaxNode MapChildren(ISyntaxMap map) => this;
    }

    private readonly List<SdfShadeParameter> m_parameters = [];
    private readonly Dictionary<string, DocumentValue?> m_values = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<(string Name, SdfShadeType Type), string> m_typedParameters = [];
    private readonly Dictionary<(SdfShadePhase, string), SdfShadeExpression> m_outputs = [];
    private readonly HashSet<ExpressionNode> m_resolving = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly List<string> m_names = [];
    private readonly Dictionary<DocumentValue, string> m_localSlots = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly HashSet<DocumentValue> m_loopLocals = new(comparer: ReferenceEqualityComparer.Instance);

    // The evaluator the program is written for: a shade program reads the stamp (SdfShadeOps.Inputs) and runs on the GPU
    // stage; a spatial program (a placement's scatter program) reads the candidate sample and its ground
    // (SdfShadeOps.SpatialInputs) and runs on the fixed-point spatial tier, its document values entering as constants.
    private readonly SdfShadeEvaluators m_evaluator;
    private readonly IReadOnlyList<SdfShadeInput> m_inputs;

    private readonly List<SdfSpatialOutput> m_spatialOutputs = [];
    private string m_spatialName = "spatial";

    private WorldShadeLowering(SdfShadeEvaluators evaluator = SdfShadeEvaluators.Presentation) {
        m_evaluator = evaluator;
        m_inputs = ((evaluator == SdfShadeEvaluators.Spatial) ? SdfShadeOps.SpatialInputs : SdfShadeOps.Inputs);
    }

    private bool Spatial => (m_evaluator == SdfShadeEvaluators.Spatial);

    private bool IsInput(string name) => m_inputs.Any(predicate: i => (i.Name == name));

    private int m_nextParameter;
    // A composed program (`shade: [a, b]`) lowers its elements in order into one program. While a later element lowers,
    // this holds the surface outputs every earlier element wrote, which its surface phase reads as its material
    // (ReadComposed); null for the first element and for a program that composes nothing.
    private Dictionary<string, SdfShadeExpression>? m_inherited;
    // The phase whose block is lowering, or null outside a phase block (a template's top-level let).
    private SdfShadePhase? m_phase;

    // One compilation's programs: every program its `shade` values lowered, under its identity (ShadeReference.KeyOf),
    // and each lowered program expression's identity in this compilation (CacheKeyOf) with the program it lowered to. A
    // use lowers to its program's key, so a palette row a let or a template repeats (every exhibit's plinth) lowers its
    // program once, holds it once in the document's `shades` table (Programs) and costs one key a use.
    private sealed class Compilation {
        public Dictionary<ExpressionNode, string[]> FreeNames { get; } = new(comparer: ReferenceEqualityComparer.Instance);
    }

    [SideTable(reason: "indexes the free names of each callable examined by shade lowering")]
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DocumentEvaluationBudget, Compilation> Compilations = new();

    internal static readonly DocumentCatalogEncoding<ProgramJson> ShadePrograms = new(
        name: "ShadePrograms",
        digest: static program => DocumentCatalogDigests.Text(text: ShadeReference.KeyOf(definition: program.Definition)),
        write: static (writer, program) => program.Write(writer: writer),
        read: ProgramJson.Read);

    private static DocumentCatalogView<ProgramJson> Programs(DocumentScope scope) =>
        DocumentCatalog<ProgramJson>.Of(encoding: ShadePrograms, scope: scope, shared: true);
    private static DocumentCatalogView<string> LoweredPrograms(DocumentScope scope) =>
        DocumentCatalog<string>.Of(digest: DocumentCatalogDigests.Text, name: "LoweredShadePrograms", scope: scope, shared: true);

    /// <summary>Returns the programs a compilation's <c>shade</c> values lowered, each under its key, in the order they
    /// were first lowered; empty when it lowered none. No document holds them: the canonical walk places a clone of each
    /// its document keeps (<see cref="WorldDocumentMembers"/>), so none of the document's own walks reads a program.</summary>
    internal static IReadOnlyDictionary<string, ProgramJson> ProgramsOf(DocumentEvaluationBudget budget) =>
        DocumentCatalog<ProgramJson>.SharedEntries(budget: budget, name: ShadePrograms.Name);

    /// <summary>A program's document form: its JSON, held once for every compilation that lowers the program, and what
    /// placing it in a compilation's output charges. The JSON is canonical as serialized: the document's canonical walks
    /// write a serialized program exactly as they find it, so it is placed without them.</summary>
    internal sealed class ProgramJson {
        private static readonly CodeDerivedCache<string, ProgramJson> ReadPrograms = new(
            capacity: 256, weigh: static program => ((2L * program.m_text!.Length) + (64L * program.Charge.Work)),
            weightCapacity: (16L << 20));

        // Never placed or changed: every placement is a clone, which shares the node's parsed bytes until it is read.
        private readonly JsonNode m_node;

        private string? m_text;

        internal ProgramJson(SdfShadeDefinition definition, string? text = null) {
            Definition = definition;
            m_text = text;
            m_node = ((text is null)
                ? JsonSerializer.SerializeToNode(value: definition, jsonTypeInfo: CreationJsonContext.Document.SdfShadeDefinition)!
                : JsonNode.Parse(json: text)!);
            // Measured as the value it spells, so the held node itself is only ever cloned, never read node by node.
            Charge = DocumentEvaluationBudget.Measure(value: DocumentValue.From(node: m_node.DeepClone()));
        }

        /// <summary>Gets the admitted program's definition, which the JSON spells.</summary>
        public SdfShadeDefinition Definition { get; }
        /// <summary>Gets what the program costs a compilation that places it.</summary>
        public DocumentCharge Charge { get; }

        /// <summary>Returns the program's JSON for one document to place.</summary>
        /// <returns>A node no other document holds.</returns>
        public JsonNode Place() => m_node.DeepClone();

        // Catalog journals from different evaluations can carry the same program.
        internal static ProgramJson Read(BinaryReader reader) => ReadPrograms.GetOrAdd(key: reader.ReadString(), derive: static text =>
            new ProgramJson(definition: (JsonSerializer.Deserialize(json: text, jsonTypeInfo: CreationJsonContext.Document.SdfShadeDefinition) ??
                throw new InvalidDataException(message: "A kept shade program has no definition.")), text: text));
        internal void Write(BinaryWriter writer) => writer.Write(value: (m_text ??= m_node.ToJsonString()));
    }

    // Each admitted program's JSON, derived once: SdfShadeProgram.Compile answers equal source content with one held
    // program, whose definition is this table's key, so a reload that lowers the programs it lowered before serializes,
    // parses and measures none of them again.
    private static readonly Puck.Abstractions.CodeDerivedTable<SdfShadeDefinition, ProgramJson> Serialized = new();

    /// <summary>Returns <paramref name="program"/>'s document form, derived the first time any compilation asks.</summary>
    /// <param name="program">The admitted program.</param>
    /// <returns>The held form.</returns>
    internal static ProgramJson JsonOf(SdfShadeProgram program) => Serialized.GetValue(key: program.Definition, derive: static definition => new ProgramJson(definition: definition));
    /// <summary>Returns whether an expression is written in a shade program's own form: a call to a shade template, or
    /// a list or a <c>??</c> holding one. A value written so means a program wherever it stands, so a material row a
    /// function builds as data (<c>base with { shade [base.shade ?? null, cel(...)] }</c>) holds the program's key
    /// rather than the call's value; any other value (<c>{ shade: 42 }</c>) stays data.</summary>
    /// <param name="expression">The value as written.</param>
    /// <param name="scope">The scope it is written in.</param>
    /// <returns><see langword="true"/> when the expression writes a shade program.</returns>
    internal static bool WritesProgram(ExpressionNode expression, DocumentScope scope) => expression switch {
        CallExpressionNode call => (scope.TryTemplate(name: call.Name, template: out var template) && template.IsShade),
        ArrayExpressionNode list => list.Elements.Any(predicate: element => WritesProgram(expression: element, scope: scope)),
        BinaryExpressionNode { Operator: "??" } coalesce => (WritesProgram(expression: coalesce.Left, scope: scope) || WritesProgram(expression: coalesce.Right, scope: scope)),
        _ => false,
    };

    public static DocumentValue? Lower(ExpressionNode expression, DocumentScope scope) {
        // A use written as a key is the document's own spelling of a use: it names a row of the root `shades` table, which
        // the canonical walk (WorldDocumentMembers) refuses in a whole document that does not hold it, and which every
        // door that loads the world checks is that program's identity (WorldShadeTable).
        if (expression is LiteralExpressionNode { Value: string { Length: > 0 } written }) {
            return scope.Budget.Take(value: DocumentPrimitive.Create(value: written), span: expression.Span);
        }
        var compilation = Compilations.GetValue(key: scope.Budget, createValueCallback: static _ => new());
        var cacheKey = CacheKeyOf(compilation: compilation, expression: expression, scope: scope);
        var lowered = LoweredPrograms(scope: scope);

        if ((cacheKey is not null) && lowered.TryGetValue(key: cacheKey, value: out var known)) {
            return scope.Budget.Take(value: DocumentPrimitive.Create(value: known), span: expression.Span);
        }
        try {
            var lowering = new WorldShadeLowering();

            lowering.Program(expression: expression, scope: scope);
            if (scope.Diagnostics.HasErrors) { return null; }
            // A list that composes no program (`shade []`, or only rows with no `shade`) adds nothing: no program is the
            // row's own, where an inline program with no outputs would replace the world's default.
            if (lowering.m_names.Count == 0) { return null; }
            var name = ((lowering.m_names.Count > 0) ? string.Join(separator: '+', values: lowering.m_names) : "inline");
            var program = SdfShadeProgram.Compile(definition: SdfShadeComposition.Definition(name: name, outputs: lowering.m_outputs, parameters: lowering.m_parameters));
            var key = ShadeReference.KeyOf(definition: program.Definition);

            var programs = Programs(scope: scope);

            if (!programs.ContainsKey(key: key)) {
                var json = JsonOf(program: program);

                scope.Budget.Spend(charge: json.Charge, span: expression.Span);
                programs[key] = json;
            }
            if (cacheKey is not null) { lowered[cacheKey] = key; }
            return scope.Budget.Take(value: DocumentPrimitive.Create(value: key), span: expression.Span);
        } catch (SdfShadeException error) {
            scope.Diagnostics.ReportError(code: error.Code, message: error.Message, span: expression.Span);
            return null;
        } catch (DocumentEvaluationException error) {
            scope.Diagnostics.Report(diagnostic: error.ToDiagnostic());
            return null;
        } catch (OverflowException) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.ShadeCapacity, message: DiagnosticText.Compose(fix: "Simplify the program: use fewer or smaller structural loops, or fewer operations", problem: "The shade program is too large: its cost or its structural arithmetic overflowed"), span: expression.Span);
            return null;
        } catch (JsonException error) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.ShadeOperand, message: error.Message, span: expression.Span);
            return null;
        }
    }
    /// <summary>Lowers a placement's spatial program written as a value (<c>program: { density: ... }</c>, a function
    /// returning one, or a scalar standing for the density) into a serialized <see cref="SdfSpatialDefinition"/>.</summary>
    /// <param name="expression">The program as written.</param>
    /// <param name="scope">The scope it is lowered in.</param>
    /// <returns>The definition's JSON, or <see langword="null"/> after reporting a diagnostic.</returns>
    public static DocumentValue? LowerSpatial(ExpressionNode expression, DocumentScope scope) =>
        SpatialProgram(scope: scope, span: expression.Span, lower: lowering => {
            if (TryAdmittedSpatial(expression: expression, scope: scope) is { } admitted) { return admitted; }
            lowering.SpatialRoot(expression: expression, scope: scope);
            return null;
        });
    /// <summary>Lowers a placement's spatial program written as a block (<c>program { let ...; density: ... }</c>).</summary>
    /// <param name="block">The block.</param>
    /// <param name="scope">The scope it is lowered in.</param>
    /// <returns>The definition's JSON, or <see langword="null"/> after reporting a diagnostic.</returns>
    public static DocumentValue? LowerSpatialBlock(BlockNode block, DocumentScope scope) =>
        SpatialProgram(scope: scope, span: block.Span, lower: lowering => {
            if (!string.IsNullOrWhiteSpace(value: block.Name)) { lowering.m_spatialName = block.Name!; }
            var local = scope.WithConstants(scope.Constants.Derive());

            foreach (var statement in block.Statements) {
                switch (statement) {
                    case LetNode let: lowering.BindLet(let: let, scope: local); break;
                    case PropertyNode property: lowering.SpatialOutput(property: property, scope: local); break;
                    default:
                        throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, span: statement.Span, message: DiagnosticText.Compose(
                            fix: "Keep a spatial program to 'let' bindings and its outputs (density, scale, yaw, tilt, variant, materialOffset, offset)",
                            problem: "A spatial program block holds a statement it does not admit"));
                }
            }
            return null;
        });

    private static DocumentValue? SpatialProgram(DocumentScope scope, SourceSpan span, Func<WorldShadeLowering, DocumentValue?> lower) => DocumentLowering.At(context: null, scope: scope, lower: () => {
        try {
            var lowering = new WorldShadeLowering(evaluator: SdfShadeEvaluators.Spatial);
            var node = lower(arg: lowering);

            if (node is null) {
                if (scope.Diagnostics.HasErrors) { return null; }
                var definition = new SdfSpatialDefinition(Name: lowering.m_spatialName, Outputs: lowering.m_spatialOutputs.ToArray());

                _ = SdfSpatialProgram.Of(definition: definition);
                node = DocumentValue.From(node: JsonSerializer.SerializeToNode(value: definition, jsonTypeInfo: WorldJsonContext.Default.SdfSpatialDefinition));
            }
            scope.Budget.Spend(charge: DocumentEvaluationBudget.Measure(value: node), span: span);
            return scope.Budget.Take(span: span, value: node);
        } catch (SdfShadeException error) {
            scope.Diagnostics.ReportError(code: error.Code, message: error.Message, span: span);
            return null;
        } catch (DocumentEvaluationException error) {
            scope.Diagnostics.Report(diagnostic: error.ToDiagnostic());
            return null;
        }
    });

    /// <summary>Admits a placement's spatial program already lowered in its document form (<c>name</c> and
    /// <c>outputs</c>, as a decompiled document writes it, in block or value spelling), as written.</summary>
    /// <param name="value">The lowered document form.</param>
    /// <param name="scope">The scope it was lowered in.</param>
    /// <param name="span">The source span a refusal is reported at.</param>
    /// <returns>The definition's JSON, or <see langword="null"/> after reporting a diagnostic.</returns>
    public static DocumentValue? AdmitSpatial(DocumentValue? value, DocumentScope scope, SourceSpan span) =>
        SpatialProgram(scope: scope, span: span, lower: _ => Admitted(value: value));

    // A spatial program's document form (`{ name, outputs: [...] }`) is a member a source names `outputs`, which no output is.
    internal static bool IsDocumentForm(IEnumerable<string> members) => members.Contains(value: "outputs", comparer: StringComparer.Ordinal);

    private static DocumentValue? TryAdmittedSpatial(ExpressionNode expression, DocumentScope scope) =>
        (((expression is ObjectExpressionNode written) && IsDocumentForm(members: written.Properties.Select(selector: static p => p.Name)))
            ? Admitted(value: DocumentLowering.EvaluateValue(expression, scope))
            : null);
    private static DocumentValue Admitted(DocumentValue? value) {
        var definition = (value.Deserialize(jsonTypeInfo: WorldJsonContext.Default.SdfSpatialDefinition)
            ?? throw new SdfShadeException(code: "PUCK127", message: "A spatial program written as data needs a name and outputs."));

        _ = SdfSpatialProgram.Of(definition: definition);
        return value!;
    }
    // A program value: a binding of one, a function returning one, a record of outputs, or a scalar standing for the density.
    private void SpatialRoot(ExpressionNode expression, DocumentScope scope) {
        using var evaluation = scope.Budget.Enter(span: expression.Span);

        switch (expression) {
            case DocumentBoundExpression bound:
                SpatialRoot(expression: bound.Source, scope: bound.Scope);
                return;
            case IdentifierExpressionNode id when scope.TryGetExpression(name: id.Name, expression: out var declared, lexical: out var lexical):
                if (!m_resolving.Add(item: declared!)) { throw new SdfShadeException(code: "PUCK128", message: $"The spatial binding '{id.Name}' reads itself."); }
                try { SpatialRoot(expression: declared!, scope: lexical); } finally { m_resolving.Remove(item: declared!); }
                return;
            case ObjectExpressionNode outputs:
                foreach (var property in outputs.Properties) { SpatialOutput(property: property, scope: scope); }
                return;
            case CallExpressionNode { IsBuiltin: false } call when ((DocumentLowering.CallableNamed(name: call.Name, scope: scope, builtinName: ShadeBuiltin) is { Builtin: null } callee) &&
                (DocumentLowering.BindCall(call: call, callee: callee, scope: scope, bind: static (_, argument, lexical, _) => new Bound(Scope: lexical, Source: argument)) is { } body)):
                _ = DocumentLowering.InlineCall(call: call, callee: callee, scope: scope, lower: () => { SpatialRoot(expression: callee.Body, scope: body); return true; }, refused: false);
                return;
            default:
                m_spatialOutputs.Add(item: new SdfSpatialOutput(Name: "density", Value: Expression(expected: SdfShadeType.Float, expression: expression, scope: scope)));
                return;
        }
    }
    private void SpatialOutput(PropertyNode property, DocumentScope scope) {
        if (property.Name == "name") {
            if ((DocumentLowering.EvaluateValue(property.Value, scope) is DocumentPrimitive label) && label.TryGetValue<string>(value: out var text) && !string.IsNullOrWhiteSpace(value: text)) {
                m_spatialName = text;
                return;
            }
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, span: property.Span, message: "A spatial program's 'name' is a non-empty string.");
        }
        if (!SdfSpatialProgram.TryOutput(name: property.Name, kind: out _, type: out var type)) {
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, span: property.Span,
                message: $"Unknown spatial program output '{property.Name}'. Expected density, scale, yaw, tilt, variant, materialOffset or offset.");
        }
        m_spatialOutputs.Add(item: new SdfSpatialOutput(Name: property.Name, Value: Expression(expression: property.Value, scope: scope, expected: type)));
    }
    // A program expression's identity in this compilation, everything its lowering reads (Program): a shade template
    // call's template and each argument's name and value (BindParameter evaluates every argument as data or a structural
    // constant), a program read as a value by that value, a binding by what it binds, and a list by its elements in
    // order. Null for a block of phases, and for anything whose values do not evaluate cleanly, which lowers on its own.
    private static string? CacheKeyOf(ExpressionNode expression, DocumentScope scope, Compilation compilation) {
        var reported = scope.Diagnostics.Count;
        var text = new System.Text.StringBuilder();
        var active = new HashSet<ExpressionNode>(comparer: ReferenceEqualityComparer.Instance);

        try {
            return ((Append(expression: expression, scope: scope) && (scope.Diagnostics.Count == reported)) ? text.ToString() : null);
        } catch (DocumentEvaluationException) {
            return null;
        }

        bool Append(ExpressionNode expression, DocumentScope scope) {
            using var evaluation = scope.Budget.Enter(span: expression.Span);

            expression = Pairwise(expression: expression);
            switch (expression) {
                case ArrayExpressionNode composed:
                    text.Append(value: '[');
                    foreach (var element in composed.Elements) {
                        if (!Append(expression: element, scope: scope)) { return false; }
                        text.Append(value: ',');
                    }
                    text.Append(value: ']');
                    return true;
                case CallExpressionNode call when (scope.TryTemplate(name: call.Name, template: out var template) && template.IsShade):
                    if (DocumentKeptEvaluations.SyntaxDigest(declaration: template) is not { } stamp) { return false; }
                    text.Append(value: 'T').Append(value: stamp).Append(value: '(');
                    AppendText(value: call.Name);
                    foreach (var argument in call.Arguments) {
                        text.Append(value: argument.Name).Append(value: '=');
                        if (DocumentLowering.CallableOf(expression: argument.Value, scope: scope, builtinName: ShadeBuiltin) is { } callable) {
                            if (!AppendCallable(callable: callable)) { return false; }
                        } else {
                            AppendValue(value: DocumentLowering.EvaluateValue(argument.Value, scope));
                        }
                        text.Append(value: ';');
                    }
                    text.Append(value: ')');
                    return true;
                case IdentifierExpressionNode id when scope.TryGetExpression(name: id.Name, expression: out var bound, lexical: out var lexical):
                    return Append(expression: bound!, scope: lexical);
                // As Program reads them: a coalescence by the side it takes, and a value bound by need by the shade
                // template call it passes on or by its value.
                case BinaryExpressionNode { Operator: "??" } coalesce:
                    return Append(expression: ((DocumentLowering.EvaluateOptional(expression: coalesce.Left, scope: scope) is null) ? coalesce.Right : coalesce.Left), scope: scope);
                case DocumentBoundExpression { Source: CallExpressionNode passed } argument when (DocumentLowering.IsCallArgument(expression: argument) &&
                    argument.Scope.TryTemplate(name: passed.Name, template: out var passedTemplate) && passedTemplate.IsShade):
                    return Append(expression: passed, scope: argument.Scope);
                case DocumentBoundExpression argument when DocumentLowering.IsCallArgument(expression: argument):
                    text.Append(value: '=');
                    AppendValue(value: DocumentLowering.EvaluateValue(argument, scope));
                    return true;
                case LiteralExpressionNode { Value: null }:
                    text.Append(value: '0');
                    return true;
                case IdentifierExpressionNode or MemberAccessExpressionNode or IndexExpressionNode:
                    text.Append(value: '=');
                    AppendValue(value: DocumentLowering.EvaluateValue(expression, scope));
                    return true;
                default:
                    return false;
            }
        }

        void AppendValue(DocumentValue? value) => AppendText(value: (value?.ToJsonString() ?? "null"));

        void AppendText(string value) => text.Append(value: value.Length).Append(value: ':').Append(value: value);

        bool AppendCallable(DocumentCallable callable) {
            if (callable.Builtin is { } builtin) {
                text.Append(value: 'B');
                AppendText(value: builtin);
                return true;
            }
            if (!active.Add(item: callable.Declaration)) { return false; }
            try {
                if (DocumentKeptEvaluations.SyntaxDigest(declaration: callable.Declaration) is not { } stamp) { return false; }
                text.Append(value: 'F').Append(value: stamp).Append(value: '(');
                var lexical = (callable.Captures ? callable.Scope : callable.Scope.WithLocals(lambdaLocals: DocumentBindings<DocumentValue?>.Empty));

                if (!compilation.FreeNames.TryGetValue(key: callable.Declaration, value: out var names)) {
                    var free = new HashSet<string>(comparer: StringComparer.Ordinal);

                    CollectReads(node: callable.Body, bound: callable.Parameters.Select(selector: static parameter => parameter.Name).ToHashSet(comparer: StringComparer.Ordinal), free: free);
                    foreach (var parameter in callable.Parameters) {
                        if (parameter.DefaultValue is { } value) { CollectReads(bound: [], free: free, node: value); }
                    }
                    compilation.FreeNames[callable.Declaration] = names = [.. free.Order(comparer: StringComparer.Ordinal)];
                }
                if (!names.All(predicate: name => AppendRead(name: name, scope: lexical))) { return false; }
                text.Append(value: ')');
                return true;
            } finally {
                active.Remove(item: callable.Declaration);
            }
        }

        // The declaration fixes the code. Only names free in it can vary between closures.
        void CollectReads(SyntaxNode node, HashSet<string> bound, HashSet<string> free) {
            using var evaluation = scope.Budget.Enter(span: node.Span);
            var name = node switch { IdentifierExpressionNode id => id.Name, CallExpressionNode call => call.Name, _ => null };

            if (name is not null) {
                var head = QualifiedName.Parse(text: name).Head;

                if (!bound.Contains(item: head)) { free.Add(item: name); free.Add(item: head); }
            }
            foreach (var child in node.Children()) {
                var binders = SyntaxScopes.Binds(child: child, node: node, vocabulary: scope.Vocabulary);
                var inner = ((binders.Count == 0) ? bound : new HashSet<string>(collection: bound, comparer: StringComparer.Ordinal));

                foreach (var binder in binders) { inner.Add(item: binder.Name); }
                CollectReads(bound: inner, free: free, node: child);
            }
        }

        bool AppendRead(string name, DocumentScope scope) {
            if (scope.Locals.TryGetValue(key: name, value: out var value)) {
                text.Append(value: 'V');
                AppendValue(value: value);
                return true;
            }
            if (!scope.TryGetExpression(expression: out var expression, lexical: out var lexical, name: name)) {
                text.Append(value: '-');
                return true;
            }
            if (DocumentLowering.CallableOf(expression: new IdentifierExpressionNode(name), scope: scope, builtinName: ShadeBuiltin) is { } callable) {
                return AppendCallable(callable: callable);
            }
            // A value bound by need is read as its value, as a local is.
            if ((expression is DocumentBoundExpression held) && DocumentLowering.IsCallArgument(expression: held)) {
                text.Append(value: 'V');
                AppendValue(value: DocumentLowering.EvaluateValue(held, lexical));
                return true;
            }
            while (expression is DocumentBoundExpression argument) {
                (expression, lexical) = (argument.Source, argument.Scope);
            }
            if ((expression is Runtime or Variable) || !active.Add(item: expression!)) { return false; }
            try {
                using var evaluation = lexical.Budget.Enter(span: expression!.Span);

                if (expression is LiteralExpressionNode { Unit: null } literal) {
                    text.Append(value: 'V');
                    AppendValue(value: DocumentLowering.EvaluateValue(literal, lexical));
                    return true;
                }
                if ((expression is IdentifierExpressionNode id) && (lexical.Locals.ContainsKey(key: id.Name) || lexical.Constants.ContainsKey(key: id.Name))) {
                    return AppendRead(name: id.Name, scope: lexical);
                }
                text.Append(value: 'E');
                AppendText(value: PuckPrinter.PrintExpression(expression: expression!));
                var free = new HashSet<string>(comparer: StringComparer.Ordinal);

                CollectReads(bound: [], free: free, node: expression!);
                return free.Order(comparer: StringComparer.Ordinal).All(predicate: name => AppendRead(name: name, scope: lexical));
            } finally {
                active.Remove(item: expression!);
            }
        }
    }
    // A program is a shade template call, a block of phases, a binding of either, an admitted program held as a value (a
    // palette row's `shade`, read as `base.shade`), or a list of programs composed in order. In a composition each
    // element's outputs replace the same outputs of the elements before it, and its surface phase reads what they wrote
    // as its material (`material.albedo`, `surface.normal`), so a surface treatment layers over another and a light
    // response (cel) joins a surface treatment (terrain) as one program. An absent element (a row with no `shade`) adds
    // nothing.
    private void Program(ExpressionNode expression, DocumentScope scope, bool optional = false) {
        using var evaluation = scope.Budget.Enter(span: expression.Span);

        if (expression is ArrayExpressionNode composed) {
            var enclosing = m_inherited;

            foreach (var element in composed.Elements) {
                m_inherited = SdfShadeComposition.SurfaceOutputs(outputs: m_outputs);
                Program(expression: element, optional: true, scope: scope);
            }
            m_inherited = enclosing;
            return;
        }
        if ((expression is CallExpressionNode call) && scope.TryTemplate(name: call.Name, template: out var template) && template.IsShade) {
            m_names.Add(item: call.Name);
            DocumentLowering.ExpandFunction(function: template, name: call.Name, span: call.Span, scope: scope, expand: () => {
                DocumentLowering.ExpandTemplate(call, new JsonObject(), scope, (statement, _, invocation) => Phase(scope: invocation, statement: statement),
                    bindArgument: BindParameter);
                return true;
            }, refused: false);
            return;
        }
        if (expression is ObjectExpressionNode obj) {
            m_names.Add(item: "inline");
            foreach (var property in obj.Properties) {
                if (property.Value is not ObjectExpressionNode body) { throw new SdfShadeException(code: "PUCK126", message: DiagnosticText.Compose(example: "'shade { surface { ... } }'", fix: "Write each phase ('surface', 'light', 'compose') as a block", problem: "A shade phase is written as something other than a block")); }
                Phase(statement: new BlockNode(property.Name, null, null, body.Properties), scope: scope);
            }
            return;
        }
        if ((expression is IdentifierExpressionNode id) && scope.TryGetExpression(name: id.Name, expression: out var bound, lexical: out var lexical)) {
            Program(expression: bound!, optional: optional, scope: lexical); return;
        }
        // A function's parameter is bound by need, so a shade template's call passed through one is the program it writes;
        // any other argument is the value it computes.
        if (expression is DocumentBoundExpression argument) {
            if ((argument.Source is CallExpressionNode passed) && argument.Scope.TryTemplate(name: passed.Name, template: out var passedTemplate) && passedTemplate.IsShade) {
                Program(expression: passed, optional: optional, scope: argument.Scope); return;
            }
            if (ProgramValue(value: DocumentLowering.EvaluateValue(argument, scope), optional: optional, scope: scope)) { return; }
            throw NotAProgram(expression: argument.Source);
        }
        // `base.shade ?? null`: the program a row holds when it holds one, else the right side.
        if (expression is BinaryExpressionNode { Operator: "??" } coalesce) {
            Program(expression: ((DocumentLowering.EvaluateOptional(expression: coalesce.Left, scope: scope) is null) ? coalesce.Right : coalesce.Left), optional: optional, scope: scope);
            return;
        }
        // `condition ? program : null`: the side the compile-time condition picks, so a look composes a program only
        // where it has work for it.
        if (expression is ConditionalExpressionNode conditional) {
            Program(expression: (DocumentLowering.IsTruthy(node: DocumentLowering.EvaluateValue(conditional.Condition, scope)) ? conditional.WhenTrue : conditional.WhenFalse),
                optional: optional, scope: scope);
            return;
        }
        if (expression is IdentifierExpressionNode or MemberAccessExpressionNode or IndexExpressionNode or LiteralExpressionNode { Value: null }) {
            if (ProgramValue(value: DocumentLowering.EvaluateValue(expression, scope), optional: optional, scope: scope)) { return; }
        }
        throw NotAProgram(expression: expression);
    }
    private static SdfShadeException NotAProgram(ExpressionNode expression) => new(code: "PUCK126",
        message: DiagnosticText.Compose(example: "'shade: terrain(...)' or 'shade { surface { ... } }'", fix: "Write a call to a shade template, a block of 'surface', 'light', 'compose', 'ink' or 'particle' phases, an admitted program, or a list of them (a list drops its nulls)", problem: $"This 'shade' is {ExpressionDescription.Of(expression: expression)}{Where(expression: expression)}, which is none of the forms a shade takes"));
    // Where an expression was written, for a refusal inside a template or function the use site does not show.
    private static string Where(ExpressionNode expression) => ((expression.Span is { Line: > 0, Length: > 0 }) ? $" at line {expression.Span.Line.ToString(provider: CultureInfo.InvariantCulture)}, column {expression.Span.Column.ToString(provider: CultureInfo.InvariantCulture)}" : string.Empty);
    // Composes a program held as a value: an admitted definition, the key of a program this compilation lowered, or a list of
    // such (a list a function parameter carried). Answers false for a value that is none of them.
    private bool ProgramValue(DocumentValue? value, bool optional, DocumentScope scope) {
        switch (value) {
            case DocumentArray list:
                var enclosing = m_inherited;

                foreach (var element in list) {
                    m_inherited = SdfShadeComposition.SurfaceOutputs(outputs: m_outputs);
                    if (!ProgramValue(optional: true, scope: scope, value: element)) { return false; }
                }
                m_inherited = enclosing;
                return true;
            // A shade template's call evaluated as data (an object's member holding it) holds the template's name and nothing the shade reads.
            case DocumentObject { Count: > 0 } data when data.TryGetValue(name: "$type", value: out var called):
                throw new SdfShadeException(code: "PUCK126", message: DiagnosticText.Compose(
                    fix: "Write the shade where the row is written, or pass the call itself (a function's parameter carries the program its argument writes)",
                    problem: $"The shade template call '{called}(...)' reached a 'shade' as data, read through an object's member, which holds the call's value rather than its program"));
            case DocumentObject admitted:
                Import(definition: (admitted.Deserialize(jsonTypeInfo: CreationJsonContext.Document.SdfShadeDefinition)
                    ?? throw new SdfShadeException(code: "PUCK126", message: DiagnosticText.Compose(fix: "Use a row's 'shade', which names an admitted program", problem: "A value used as a shade program is not one"))));
                return true;
            // An admitted program is held by its key: a row's `shade` this compilation lowered names its program.
            case DocumentPrimitive named when named.TryGetValue<string>(value: out var key):
                Import(definition: (Programs(scope: scope).TryGetValue(key: key, value: out var held)
                    ? held.Definition
                    : throw new SdfShadeException(code: "PUCK126", message: DiagnosticText.Compose(fix: "Check that the row it reads from declares a 'shade' in this compilation", problem: $"The shade value '{key}' names no program this compilation lowered"))));
                return true;
            case null when optional:
                return true;
            default:
                return false;
        }
    }
    // Lowers an admitted program's canonical definition into this one (SdfShadeComposition.Import), its surface reads
    // seeing what earlier elements of a composition wrote, as a template's do.
    private void Import(SdfShadeDefinition definition) {
        m_names.Add(item: definition.Name);
        SdfShadeComposition.Import(definition: definition, inherited: m_inherited, outputs: m_outputs, parameters: m_parameters);
    }
    private SdfShadeExpression? ReadComposed(string name, SdfShadePhase? phase) => SdfShadeComposition.Inherited(inherited: m_inherited, name: name, phase: phase);
    private ExpressionNode BindParameter(TemplateParameterNode parameter, ExpressionNode value, DocumentScope caller) {
        try {
            return BindParameterValue(caller: caller, parameter: parameter, value: value);
        } catch (SdfShadeException error) {
            throw new DocumentEvaluationException(message: error.Message, span: value.Span, code: error.Code);
        }
    }
    private ExpressionNode BindParameterValue(TemplateParameterNode parameter, ExpressionNode value, DocumentScope caller) {
        // A function passed to a template (the height a relief differentiates) is bound as written, in the caller's scope.
        if (DocumentLowering.IsCallable(builtinName: ShadeBuiltin, expression: value, scope: caller)) { return new Bound(Scope: caller, Source: value); }
        value = RequireStructural(expression: value, scope: caller);
        if (parameter.IsStructural) {
            // A structural argument read out of a record or a list (`pen.uneven`, `rows[2]`) enters as its value: inside
            // a phase a member access names a stamp member, never the caller's data.
            return (((value is MemberAccessExpressionNode or IndexExpressionNode) || ((value is IdentifierExpressionNode named) && named.Name.Contains(value: '.')))
                ? PuckPrinter.ValueSyntax(value: DocumentLowering.EvaluateValue(value, caller))
                : value);
        }
        var data = DocumentLowering.EvaluateValue(value, caller);
        var name = $"p{m_nextParameter++}";

        _ = Literal(data);

        m_values.Add(key: name, value: data);
        return new Runtime(Parameter: name);
    }
    // A runtime slot of the parameter block, one a parameter and type it is read as.
    private SdfShadeExpression Slot(string parameter, SdfShadeType? expected) {
        var literal = Literal(node: m_values[parameter], expected: expected);

        if (Spatial) { return literal; }
        var key = (parameter, literal.Type);

        if (!m_typedParameters.TryGetValue(key: key, value: out var typedName)) {
            typedName = $"p{m_parameters.Count}";
            m_typedParameters.Add(key: key, value: typedName);
            m_parameters.Add(item: new(Name: typedName, Type: literal.Type, Bits: literal.Bits!));
        }
        return new("parameter", Name: typedName);
    }
    // A document value read in a phase. A phase `for`'s item and index shape the program and enter as constants
    // (m_loopLocals). Every other local is data the document computed outside the program, a function's argument
    // or a value a lambda captured (a relief's height reading its row's frame and seed), and enters as a runtime slot,
    // as a template's runtime argument does: rows that differ only in such data share one program and one specialized
    // kernel. Each local takes one slot however often it is read.
    private SdfShadeExpression Local(DocumentValue? local, SdfShadeType? expected) {
        // A spatial program has no parameter block: every document value it reads is a constant of its tape.
        if ((local is null) || Spatial || m_loopLocals.Contains(item: local)) { return Literal(expected: expected, node: local); }
        if (!m_localSlots.TryGetValue(key: local, value: out var name)) {
            _ = Literal(local);
            name = $"p{m_nextParameter++}";
            m_values.Add(key: name, value: local);
            m_localSlots.Add(key: local, value: name);
        }
        return Slot(expected: expected, parameter: name);
    }
    private void Phase(StatementNode statement, DocumentScope scope) {
        if (statement is LetNode let) { BindLet(let: let, scope: scope); return; }
        if ((statement is not BlockNode block) || !Enum.TryParse<SdfShadePhase>(value: block.Identifier, ignoreCase: true, result: out var phase) || !Enum.IsDefined(value: phase)) {
            throw new DocumentEvaluationException(code: "PUCK126", span: statement.Span,
                message: DiagnosticText.Compose(fix: "Keep a shade template's body to 'surface', 'light', 'compose' and 'ink' blocks", problem: "A shade template holds a statement that is not one of those blocks"));
        }
        var constants = scope.Constants.Derive();
        var local = scope.WithConstants(constants);

        m_phase = phase;
        try {
            foreach (var item in block.Statements) { Statement(phase: phase, scope: local, statement: item); }
        } finally { m_phase = null; }
    }
    private void Statement(StatementNode statement, DocumentScope scope, SdfShadePhase phase) {
        try {
            StatementCore(phase: phase, scope: scope, statement: statement);
        } catch (SdfShadeException error) {
            throw new DocumentEvaluationException(message: error.Message, span: statement.Span, code: error.Code);
        }
    }
    private void StatementCore(StatementNode statement, DocumentScope scope, SdfShadePhase phase) {
        switch (statement) {
            case LetNode let:
                BindLet(let: let, scope: scope); break;
            case PropertyNode property:
                m_outputs[(phase, property.Name)] = Expression(expression: property.Value, scope: scope, expected: SdfShadeProgram.OutputType(phase: phase, name: property.Name)); break;
            case ForStatementNode loop:
                loop = loop with { Sequence = RequireStructural(expression: loop.Sequence, scope: scope) };
                foreach (var (item, iteration) in DocumentLowering.ExpandForStatements(bindLets: false, loop: loop, scope: scope)) {
                    foreach (var name in ((string?[])[loop.Item, loop.Index])) {
                        if ((name is not null) && iteration.Locals.TryGetValue(key: name, value: out var bound) && (bound is not null)) { m_loopLocals.Add(item: bound); }
                    }
                    Statement(phase: phase, scope: iteration, statement: item);
                }
                break;
            case ExpressionStatementNode { Expression: CallExpressionNode call }:
                DocumentLowering.ExpandFunction(function: (((SyntaxNode?)scope.Templates.GetValueOrDefault(key: call.Name)) ?? call), name: call.Name, span: call.Span, scope: scope, expand: () => {
                    DocumentLowering.ExpandTemplate(call, new JsonObject(), scope, (item, _, invocation) => Statement(phase: phase, scope: invocation, statement: item));
                    return true;
                }, refused: false);
                break;
            default: throw new SdfShadeException(code: "PUCK126", message: DiagnosticText.Compose(fix: "Use only 'let', an assignment, a template call or a compile-time 'for' inside a shade phase", problem: "A shade phase holds a statement it does not admit"));
        }
    }
    private void BindLet(LetNode let, DocumentScope scope) {
        var snapshot = scope.WithConstants(scope.Constants.Derive()).WithLocals(lambdaLocals: scope.Locals);
        var bound = new Bound(Source: let.Value, Scope: snapshot);

        if (!DocumentLowering.IsCallable(expression: let.Value, scope: snapshot, builtinName: ShadeBuiltin)) {
            bound.Values.Add(key: 0, value: Expression(let.Value, snapshot));
        }
        scope.Constants[let.Name] = bound;
    }
    private SdfShadeExpression Expression(ExpressionNode expression, DocumentScope scope, SdfShadeType? expected = null) {
        using var evaluation = scope.Budget.Enter(span: expression.Span);

        try {
            return ExpressionCore(expected: expected, expression: expression, scope: scope);
        } catch (SdfShadeException error) {
            throw new DocumentEvaluationException(message: error.Message, span: expression.Span, code: error.Code);
        }
    }
    // A shade program's operations take two operands or one, so a run of one operator level or one prefix operator is
    // read as the operations it stands for.
    private static ExpressionNode Pairwise(ExpressionNode expression) => (expression switch {
        ChainExpressionNode chain => chain.ToBinary(),
        PrefixChainExpressionNode prefixes => prefixes.ToUnary(),
        _ => expression,
    });
    private SdfShadeExpression ExpressionCore(ExpressionNode expression, DocumentScope scope, SdfShadeType? expected) {
        expression = Pairwise(expression: expression);
        switch (expression) {
            case Bound bound:
                var expectedKey = (expected ?? 0);
                if (((expected is null) || !SdfShadeOps.IsUInt(type: expected.Value)) && bound.Values.TryGetValue(key: 0, value: out var inferred)) { return inferred; }
                if (!bound.Values.TryGetValue(key: expectedKey, value: out var value)) {
                    value = DocumentLowering.ExpandAsBound(scope: bound.Scope, atBinding: bound.Expanding, expand: () => Expression(expression: bound.Source, scope: bound.Scope, expected: expected));
                    bound.Values.Add(key: expectedKey, value: value);
                }
                return value;
            // A document function's argument is the value the call computed where it was written, as a local is.
            case DocumentBoundExpression argument when DocumentLowering.IsCallArgument(expression: argument):
                return Local(expected: expected, local: DocumentLowering.EvaluateValue(argument, scope));
            case DocumentBoundExpression argument:
                return Expression(expression: argument.Source, scope: argument.Scope, expected: expected);
            case UnitAnnotationNode annotated:
                return (TryStructuralLiteral(expected: expected, expression: annotated, literal: out var unitLiteral, scope: scope)
                    ? unitLiteral
                    : Expression(expression: annotated.Value, scope: scope, expected: expected));
            case Runtime parameter:
                return Slot(parameter: parameter.Parameter, expected: expected);
            case IdentifierExpressionNode id:
                if ((id.Name.Length > 2) && (id.Name[^2] == '.') && DocumentLowering.TryComponentIndex(member: id.Name[^1..], index: out var channel)) {
                    var parent = new IdentifierExpressionNode(Name: id.Name[..^2]) with { Offset = id.Offset, Length = (id.Length - 2), Line = id.Line, Column = id.Column };

                    return LowerIndex(
                        expected: expected,
                        index: new LiteralExpressionNode(Value: channel),
                        scope: scope,
                        site: id,
                        target: parent
                    );
                }
                if (scope.Locals.TryGetValue(key: id.Name, value: out var local)) { return Local(expected: expected, local: local); }
                if (scope.TryGetExpression(name: id.Name, expression: out var declared, lexical: out var lexical)) {
                    if (!m_resolving.Add(item: declared!)) { throw new SdfShadeException(code: "PUCK128", message: DiagnosticText.Compose(fix: "Define the binding from other values, or rename the earlier one it reads", problem: $"The shade binding '{id.Name}' reads itself before it is defined")); }
                    try { return Expression(expected: expected, expression: declared!, scope: lexical); } finally { m_resolving.Remove(item: declared!); }
                }
                // The language's named constants (`pi`) are the numbers a document reads them as; a binding of the name hides one.
                if (DocumentBuiltins.NamedConstants.TryGetValue(key: id.Name, value: out var named)) { return Literal(expected: expected, node: DocumentPrimitive.Create(value: named)); }
                if (!IsInput(name: id.Name) &&
                    (QualifiedName.Parse(text: id.Name) is { IsQualified: true, IsWellFormed: true } path) &&
                    (scope.Locals.ContainsKey(key: path.Head) || scope.TryGetExpression(name: path.Head, expression: out _, lexical: out _)) &&
                    TryStructuralLiteral(expected: expected, expression: id, literal: out var dotted, scope: scope)) {
                    return dotted;
                }
                return Read(at: id, name: id.Name);
            case MemberAccessExpressionNode member:
                if ((Qualified(node: member) is { } qualified) && IsInput(name: qualified)) { return Read(at: member, name: qualified); }
                if (TryStructuralLiteral(expected: expected, expression: member, literal: out var record, scope: scope)) { return record; }
                if (DocumentLowering.TryComponentIndex(member: member.Member, index: out var component)) {
                    return LowerIndex(
                        expected: expected,
                        index: new LiteralExpressionNode(Value: component),
                        scope: scope,
                        site: member,
                        target: member.Target
                    );
                }
                return Read(at: member, name: (Qualified(node: member) ?? member.Member));
            case IndexExpressionNode index when (Qualified(node: index.Target) is "lanes.slot" or "lanes.world"):
                var selector = DocumentLowering.EvaluateValue(RequireStructural(expression: index.Index, scope: scope), scope);
                if (!int.TryParse(s: selector?.ToString(), style: NumberStyles.Integer, provider: CultureInfo.InvariantCulture, result: out var lane) || (lane is < 0 or > 3)) {
                    throw new SdfShadeException(code: "PUCK127", message: DiagnosticText.Compose(example: "'lanes.slot[2]'", fix: "Index with a whole number from 0 to 3 that is known when the program is compiled", problem: "A shade lane selector is not a whole number from 0 to 3"));
                }
                return Read(name: $"{Qualified(node: index.Target)}{lane}");
            // A vector's component by a number the compiler knows: `v[0]` and `v.x` share this one path.
            case IndexExpressionNode vector:
                return LowerIndex(expected: expected, index: vector.Index, scope: scope, site: vector, target: vector.Target);
            // `let x = value in body`: the value is bound for the body alone, as a shade `let` binds it for a phase.
            case LetExpressionNode letIn:
                if (scope.Locals.ContainsKey(key: letIn.Name)) {
                    throw new SdfShadeException(code: "PUCK126", message: DiagnosticText.Compose(fix: $"Rename the 'let' or the parameter named '{letIn.Name}'", problem: $"The 'let {letIn.Name}'{Where(expression: letIn)} has the name of a function parameter it would hide"));
                }
                var held = new Bound(Source: letIn.Value, Scope: scope.WithConstants(scope.Constants.Derive()).WithLocals(lambdaLocals: scope.Locals));
                var inner = scope.Constants.Derive();

                if (!DocumentLowering.IsCallable(expression: letIn.Value, scope: held.Scope, builtinName: ShadeBuiltin)) {
                    held.Values.Add(key: 0, value: Expression(letIn.Value, held.Scope));
                }
                inner[letIn.Name] = held;
                return Expression(expression: letIn.Body, scope: scope.WithConstants(inner), expected: expected);
            case CallExpressionNode { Name: "reduce" } fold when ((fold.Arguments.Count == 3) && (DocumentLowering.CallableOf(expression: fold.Arguments[2].Value, scope: scope, builtinName: ShadeBuiltin) is { } step)):
                return Reduce(expected: expected, fold: fold, scope: scope, step: step);
            case LiteralExpressionNode or ColorExpressionNode:
                return Literal(node: DocumentLowering.EvaluateValue(expression, scope), expected: expected);
            case ArrayExpressionNode array:
                if (expected == SdfShadeType.UInt3) { return Literal(node: DocumentLowering.EvaluateValue(RequireStructural(expression: array, scope: scope), scope), expected: expected); }
                return new($"float{array.Elements.Count}", array.Elements.Select(selector: a => Expression(a, scope)).ToArray());
            case BinaryExpressionNode binary:
                if (binary.Operator is ">" or ">=") {
                    return new(((binary.Operator == ">") ? "<" : "<="), [Expression(binary.Right, scope), Expression(binary.Left, scope)]);
                }
                if (binary.Operator == "!=") {
                    return new("select", [new("==", [Expression(binary.Left, scope), Expression(binary.Right, scope)]), Literal(DocumentPrimitive.Create(value: 0)), Literal(DocumentPrimitive.Create(value: 1))]);
                }
                if (!SdfShadeOps.Table.Any(predicate: o => (o.Name == binary.Operator))) { throw Unwritable(expression: binary); }
                var operandType = (((expected is { } integer) && SdfShadeOps.IsUInt(type: integer)) ? expected : null);
                return new(binary.Operator, [Expression(expression: binary.Left, scope: scope, expected: operandType), Expression(expression: binary.Right, scope: scope, expected: operandType)]);
            case UnaryExpressionNode { Operator: "-" } unary:
                return new("negate", [Expression(unary.Operand, scope)]);
            case ConditionalExpressionNode conditional:
                if (TryStructuralLiteral(expected: SdfShadeType.Float, expression: conditional.Condition, literal: out var condLit, scope: scope) &&
                    (condLit.Op == "constant") &&
                    (condLit.Bits is [var condBits])) {
                    return Expression(expression: ((BitConverter.UInt32BitsToSingle(value: condBits) != 0f) ? conditional.WhenTrue : conditional.WhenFalse), scope: scope, expected: expected);
                }
                return new("select", [Expression(conditional.Condition, scope), Expression(expression: conditional.WhenTrue, scope: scope, expected: expected), Expression(expression: conditional.WhenFalse, scope: scope, expected: expected)]);
            // A declared function, or a function a template or function was given (`hollows(p)`): its body inlined with each
            // parameter bound to its argument, lowered lazily where it is read.
            case CallExpressionNode { IsBuiltin: false } call when (DocumentLowering.CallableNamed(name: call.Name, scope: scope, builtinName: ShadeBuiltin) is { } callee):
                return Apply(call: call, callee: callee, expected: expected, scope: scope);
            // The document language's `fraction` and `clamp`, which the table has no op for, lower to the ops that make them
            // (`x - floor(x)`, `min(max(x, lo), hi)`), so a function an author wrote by hand and the name are one program.
            case CallExpressionNode fraction when ((DocumentBuiltins.Canonical(name: fraction.Name) == "fraction") && (fraction.Arguments.Count == 1)):
                var fractionOf = Expression(fraction.Arguments[0].Value, scope);
                return new("-", [fractionOf, new("floor", [fractionOf])]);
            case CallExpressionNode { Name: "clamp", Arguments.Count: 3 } clamp:
                return new("min", [new("max", [Expression(clamp.Arguments[0].Value, scope), Expression(clamp.Arguments[1].Value, scope)]), Expression(clamp.Arguments[2].Value, scope)]);
            case CallExpressionNode { Name: "gradient" } gradient when (gradient.Arguments.Count == 2):
                return Gradient(point: gradient.Arguments[0].Value, height: gradient.Arguments[1].Value, scope: scope);
            case Variable:
                return new("variable");
            case CallExpressionNode { Name: "uint" } cast when (cast.Arguments.Count == 1):
                return Literal(node: DocumentLowering.EvaluateValue(RequireStructural(expression: cast.Arguments[0].Value, scope: scope), scope), expected: SdfShadeType.UInt);
            case CallExpressionNode { Name: "shape" } shape when (shape.Arguments.Count == 2):
                var descriptor = DocumentLowering.EvaluateValue(RequireStructural(expression: shape.Arguments[0].Value, scope: scope), scope);
                var parsed = (descriptor.Deserialize(jsonTypeInfo: CreationJsonContext.Document.SdfShadeShape)
                    ?? throw new SdfShadeException(code: "PUCK127", message: DiagnosticText.Compose(fix: "Pass a descriptor that the compiler can evaluate, such as a constant", problem: "A 'shape' call is given a descriptor that is not structural")));
                return new("shape", [Expression(shape.Arguments[1].Value, scope)], Shape: parsed);
            // The document language's `sign`, `hypotenuse` and two-argument `logarithm`, which the table has no op for.
            case CallExpressionNode { Name: "sign", Arguments.Count: 1 } sign:
                var signed = Expression(sign.Arguments[0].Value, scope);
                return new("-", [new("<", [Literal(DocumentPrimitive.Create(value: 0)), signed]), new("<", [signed, Literal(DocumentPrimitive.Create(value: 0))])]);
            case CallExpressionNode hypotenuse when ((DocumentBuiltins.Canonical(name: hypotenuse.Name) == "hypotenuse") && (hypotenuse.Arguments.Count == 2)):
                var (legA, legB) = (Expression(hypotenuse.Arguments[0].Value, scope), Expression(hypotenuse.Arguments[1].Value, scope));
                return new("sqrt", [new("+", [new("*", [legA, legA]), new("*", [legB, legB])])]);
            case CallExpressionNode { Name: "logarithm", Arguments.Count: 2 } logarithm:
                return new("/", [new("log2", [Expression(logarithm.Arguments[0].Value, scope)]), new("log2", [Expression(logarithm.Arguments[1].Value, scope)])]);
            case CallExpressionNode call:
                return Operation(call: call, expected: expected, scope: scope);
            default: throw Unwritable(expression: expression);
        }
    }

    // The document language's names for what the table spells another way: the canonical name of each alias the table holds
    // (`sine` for `sin`, `squareRoot` for `sqrt`, from ExpressionVocabulary.Aliases) and the rule language's `minimum`
    // and `maximum` for `min` and `max`. A call by either spelling is one operation.
    private static readonly Dictionary<string, string> Spellings = Spelled();

    private static string? ShadeBuiltin(string name) => (Spellings.GetValueOrDefault(key: name) ??
        ((SdfShadeOps.Table.Any(predicate: operation => (operation.Name == name)) || (name is "gradient" or "uint" or "shape")) ? name : null));
    private static Dictionary<string, string> Spelled() {
        var spellings = new Dictionary<string, string>(comparer: StringComparer.Ordinal) { ["minimum"] = "min", ["maximum"] = "max" };

        foreach (var (alias, canonical) in ExpressionVocabulary.Aliases) {
            if (SdfShadeOps.Table.Any(predicate: o => (o.Name == alias))) { spellings[canonical] = alias; }
        }
        return spellings;
    }
    private SdfShadeExpression Operation(CallExpressionNode call, DocumentScope scope, SdfShadeType? expected) {
        var name = (Spellings.TryGetValue(key: call.Name, value: out var spelled) ? spelled : call.Name);

        if (SdfShadeOps.Table.FirstOrDefault(predicate: o => (o.Name == name)) is not { } info) { throw UnknownOperation(call: call, scope: scope); }
        if (!info.Evaluators.HasFlag(flag: m_evaluator)) {
            throw new SdfShadeException(code: "PUCK126", message: (Spatial
                ? $"'{name}'{Where(expression: call)} is a presentation operation; a placement program cannot read it."
                : $"'{name}'{Where(expression: call)} is a placement operation; a shade program cannot read it."));
        }
        // `field(row, point)` or `field(region, row, point)`: the row is named where the program compiles, the point at run time.
        if (info.Op is SdfShadeOp.Field or SdfShadeOp.FieldGradient) {
            if (call.Arguments.Count is not (2 or 3)) {
                throw new SdfShadeException(code: "PUCK127", message: DiagnosticText.Compose(example: "'field(\"moisture\", surface.position)'", fix: "Name the row (and optionally its region first), then the point", problem: $"A 'field' read{Where(expression: call)} takes two or three operands"));
            }
            var names = call.Arguments.Take(count: (call.Arguments.Count - 1)).Select(selector: a =>
                (((DocumentLowering.EvaluateValue(RequireStructural(expression: a.Value, scope: scope), scope) is DocumentPrimitive text) && text.TryGetValue<string>(value: out var named) && !string.IsNullOrWhiteSpace(value: named))
                    ? named
                    : throw new SdfShadeException(code: "PUCK127", message: $"A 'field' read{Where(expression: call)} names its region and row with text known when the program compiles."))).ToArray();

            return new(name, [Expression(expression: call.Arguments[^1].Value, scope: scope, expected: SdfShadeType.Float3)], Name: string.Join(separator: '/', value: names));
        }
        // `lane(name)`: the world render lane is named where the program compiles; its key is the operand, the name kept
        // for the world's validation.
        if (info.Op == SdfShadeOp.Lane) {
            if ((call.Arguments.Count != 1) ||
                (DocumentLowering.EvaluateValue(RequireStructural(expression: call.Arguments[0].Value, scope: scope), scope) is not DocumentPrimitive text) ||
                !text.TryGetValue<string>(value: out var lane) || string.IsNullOrWhiteSpace(value: lane)) {
                throw new SdfShadeException(code: "PUCK127", message: DiagnosticText.Compose(example: "'lane(\"rainfallWet\")'", fix: "Name the world's render lane with text known when the program compiles", problem: $"A 'lane' read{Where(expression: call)} takes one lane name"));
            }

            return new("lane", [new SdfShadeExpression("constant", Type: SdfShadeType.UInt, Bits: [SdfShadeOps.NameKey(name: lane)])], Name: lane);
        }
        return new(name, call.Arguments.Select(selector: (a, i) => Expression(expression: a.Value, scope: scope,
            expected: ((name == "hash") ? SdfShadeType.UInt3 :
            (((name == "xor") && (expected == SdfShadeType.UInt3)) ? SdfShadeType.UInt3 :
            ((((name is "lattice" or "latticeGradient" or "lines" or "cells" or "cellBorder" or "cellBorderGradient") && (i == 1)) || (name == "xor")) ? SdfShadeType.UInt :
            (((name == "select") && (i > 0)) ? expected : null)))))).ToArray());
    }
    // A call whose name is no shade operation: a value that hides a function of the name (a template parameter or a `let`
    // beside a top-level `function`), a document builtin that only computes at compile time, or a misspelling.
    private static SdfShadeException UnknownOperation(CallExpressionNode call, DocumentScope scope) {
        string? valueIs = null;

        if (scope.TryGetExpression(name: call.Name, expression: out var bound, lexical: out _)) {
            valueIs = (bound switch {
                Runtime => "a template parameter",
                Bound let => $"the value '{ExpressionDescription.Quote(expression: let.Source)}'",
                _ => null,
            });
        }
        if (DocumentLowering.ValueCalledAsFunction(call: call, scope: scope, valueIs: valueIs, where: Where(expression: call)) is { } clash) {
            return new(code: "PUCK126", message: clash);
        }
        var near = DocumentNearestNames.Suggestion(name: call.Name, candidates: SdfShadeOps.Table.Select(selector: o => o.Name).Concat(second: Spellings.Keys));

        return new(code: "PUCK126", message: ((DocumentBuiltins.Names.Contains(item: call.Name) || (call.Name is "reduce" or "map" or "range"))
            ? DiagnosticText.Compose(
                fix: "Use it only in a structural argument, such as a loop's range, or write the arithmetic with the shade operations",
                problem: $"'{call.Name}'{Where(expression: call)} is a document function that runs while the document compiles; a shade program has no operation of that name")
            : $"{DiagnosticText.Compose(problem: $"A shade program has no operation or function named '{call.Name}'{Where(expression: call)}")}{near}"));
    }
    // What a shade program has no word for, named: the construct as written, and the nearest spelling it admits.
    private static SdfShadeException Unwritable(ExpressionNode expression) {
        expression = Pairwise(expression: expression);
        var (what, fix) = expression switch {
            LambdaExpressionNode => ("a function written inline", "Name it with 'function' and call it by name, or pass it where a function, a template or 'gradient' takes one"),
            ObjectExpressionNode or WithExpressionNode => ("a record", "Records are compile-time data: read one member of a structural parameter or a 'let', such as 'pen.width', and write no record in a phase"),
            UnaryExpressionNode { Operator: "not" or "!" } => ("the operator 'not'", "Write the opposite as '1 - condition', or swap the arms of 'select'"),
            UnaryExpressionNode unary => ($"the operator '{unary.Operator}'", "Write it with a shade operation, such as '-x' for a sign change"),
            BinaryExpressionNode { Operator: "and" } => ("the operator 'and'", "Multiply the two 0 or 1 conditions, or take the 'min' of them"),
            BinaryExpressionNode { Operator: "or" } => ("the operator 'or'", "Take the 'max' of the two 0 or 1 conditions"),
            BinaryExpressionNode { Operator: "%" } => ("the operator '%'", "Write 'x - y * floor(x / y)'"),
            BinaryExpressionNode binary => ($"the operator '{binary.Operator}'", "Write it with the operators and operations a shade program has: '+', '-', '*', '/', '<', '<=', '>', '>=', '==', '!=' and the named ones"),
            InterpolatedStringNode => ("text", "A shade program reads numbers, vectors and colours; text is compile-time data, read through a structural parameter"),
            _ => (ExpressionDescription.Of(expression: expression), "Rewrite it with the shade operations, names and numbers a shade program admits"),
        };

        return new(code: "PUCK126", message: DiagnosticText.Compose(fix: fix, problem: $"A shade program has no word for {what}: '{ExpressionDescription.Quote(expression: expression)}'{Where(expression: ((expression is UnaryExpressionNode { Span.Length: 0 } bare) ? bare.Operand : expression))}"));
    }
    // `gradient(point, q => height)`: the exact gradient of the height function at the point, which the shade compiler
    // differentiates (SdfShadeProgram's Differentiation). The function's parameter reads as the point it is
    // differentiated along; everything else it reads is held at its value there.
    private SdfShadeExpression Gradient(ExpressionNode point, ExpressionNode height, DocumentScope scope) {
        var callee = (DocumentLowering.CallableOf(builtinName: ShadeBuiltin, expression: height, scope: scope)
            ?? throw new SdfShadeException(code: "PUCK126", message: DiagnosticText.Compose(example: "'gradient(surface.position, q => shadeFbm(q * 4, uint(7)))'", fix: "Pass the height as a function of one point", problem: "A gradient's height is not a function of the point")));

        if ((callee.Builtin is null) && (callee.Parameters.Count != 1)) {
            throw new SdfShadeException(code: "PUCK126", message: DiagnosticText.Compose(example: "'q => shadeFbm(q, seed)'", fix: "Write the height as a function of one point", problem: $"A gradient's height function takes {callee.Parameters.Count} parameters"));
        }
        var call = new CallExpressionNode(Name: (callee.Builtin ?? "height"), Arguments: [new ArgumentNode(null, new Variable())], Offset: height.Offset, Length: height.Length, Line: height.Line, Column: height.Column);

        return new("gradient", [Expression(point, scope), Apply(call: call, callee: callee, expected: SdfShadeType.Float, scope: scope)]);
    }
    private SdfShadeExpression Apply(CallExpressionNode call, DocumentCallable callee, DocumentScope scope, SdfShadeType? expected) {
        if (callee.Builtin is not null) { return Expression(expression: callee.BuiltinCall(call: call), scope: scope, expected: expected); }
        return ((DocumentLowering.BindCall(call: call, callee: callee, scope: scope, bind: static (_, argument, lexical, _) => new Bound(Scope: lexical, Source: argument)) is { } body)
            ? DocumentLowering.InlineCall(call: call, callee: callee, scope: scope, lower: () => Expression(expression: callee.Body, scope: body, expected: expected), refused: Literal(DocumentPrimitive.Create(value: 0)))
            : Literal(DocumentPrimitive.Create(value: 0)));
    }
    // A compile-time reduce over a structural array unrolls into one expression: the running value is the shade
    // expression folded so far and each item enters as its value, so `reduce(range(0, octaves), ...)` lowers to the
    // program the hand-unrolled sum would (ergonomic is optimal).
    private SdfShadeExpression Reduce(CallExpressionNode fold, DocumentCallable step, DocumentScope scope, SdfShadeType? expected) {
        if ((step.Builtin is null) && (step.Parameters.Count != 2)) {
            throw new SdfShadeException(code: "PUCK126", message: "A shade 'reduce' function takes the running value and the item.");
        }
        var items = ((DocumentLowering.EvaluateValue(RequireStructural(expression: fold.Arguments[0].Value, scope: scope), scope) as DocumentArray)
            ?? throw new SdfShadeException(code: "PUCK127", message: DiagnosticText.Compose(example: "'reduce(range(0, octaves), 0, (sum, i) => ...)'", fix: "Reduce over an array the compiler knows, such as a range of structural numbers", problem: "A shade 'reduce' runs over something that is not an array known when the program is compiled")));
        var running = Expression(expression: fold.Arguments[1].Value, scope: scope, expected: expected);

        foreach (var value in items) {
            var held = new Bound(Source: fold.Arguments[1].Value, Scope: scope);

            held.Values.Add(key: 0, value: running);
            var call = fold with { Name = (step.Builtin ?? "reduce step"), Arguments = [new(null, held), new(null, PuckPrinter.ValueSyntax(value: value))] };

            running = Apply(call: call, callee: step, expected: expected, scope: scope);
        }
        return running;
    }
    // The one path for a component or index read (`v[1]` and `v.y`): fold compile-time data first, then emit a
    // runtime vector component read.
    private SdfShadeExpression LowerIndex(ExpressionNode target, ExpressionNode index, ExpressionNode site, DocumentScope scope, SdfShadeType? expected) {
        var indexed = ((site as IndexExpressionNode) ?? new IndexExpressionNode(Target: target, Index: index, Offset: site.Offset, Length: site.Length, Line: site.Line, Column: site.Column));

        if (TryStructuralLiteral(expected: expected, expression: indexed, literal: out var item, scope: scope)) {
            return item;
        }
        var position = DocumentLowering.EvaluateValue(RequireStructural(expression: index, scope: scope), scope);

        if (!int.TryParse(s: position?.ToString(), style: NumberStyles.Integer, provider: CultureInfo.InvariantCulture, result: out var ordinal) || (ordinal is < 0 or > 3)) {
            throw new SdfShadeException(code: "PUCK127", message: DiagnosticText.Compose(example: "'v[1]' or 'v.y'", fix: "Index a vector with a whole number from 0 to 3 that is known when the program is compiled", problem: $"A shade vector is indexed by something other than 0, 1, 2 or 3{Where(expression: site)}"));
        }
        return new("component", [Expression(target, scope)], Name: ordinal.ToString(provider: CultureInfo.InvariantCulture));
    }
    // Reads a member or element of compile-time data (`stops[i].color`, `size[0]`, `wide.y`) as the literal it
    // evaluates to, or answers false when the expression reads anything the program supplies at run time.
    private bool TryStructuralLiteral(ExpressionNode expression, DocumentScope scope, SdfShadeType? expected, out SdfShadeExpression literal) {
        literal = null!;
        DocumentValue? value;
        // The probe is speculative: whatever it reports, through this scope or a template's own lexical one, is dropped,
        // since a read of the program's own values is no error of the document.
        var diagnostics = scope.Diagnostics;
        var mark = diagnostics.Count;
        var refused = false;

        try {
            // A name the program reads at run time evaluates to its own text, which an index would take a character of.
            var indexed = expression switch {
                IndexExpressionNode i => i.Target,
                MemberAccessExpressionNode m => m.Target,
                _ => null,
            };

            if ((indexed is not null) && (DocumentLowering.EvaluateValue(RequireStructural(expression: indexed, runtimeInputs: m_inputs, scope: scope), scope) is DocumentPrimitive { } text) && text.TryGetValue<string>(value: out _)) {
                return false;
            }
            value = DocumentLowering.EvaluateValue(RequireStructural(expression: expression, runtimeInputs: m_inputs, scope: scope), scope);
            for (var index = mark; (index < diagnostics.Count); index++) {
                refused |= (diagnostics[index].Severity == DiagnosticSeverity.Error);
            }
        } catch (Exception error) when ((error is RuntimeRead or SdfShadeException or DocumentEvaluationException)) {
            return false;
        } finally {
            diagnostics.TruncateTo(count: mark);
        }
        if (refused || (value is not (DocumentPrimitive or DocumentArray))) { return false; }
        literal = Literal(expected: expected, node: value);
        return true;
    }
    private static string? Qualified(ExpressionNode node) => node switch {
        IdentifierExpressionNode id => id.Name,
        MemberAccessExpressionNode member when (Qualified(node: member.Target) is { } head) => $"{head}.{member.Member}",
        _ => null,
    };
    private SdfShadeExpression Read(string name, ExpressionNode? at = null) {
        if (ReadComposed(name: name, phase: m_phase) is { } written) { return written; }
        var input = m_inputs.FirstOrDefault(predicate: i => (i.Name == name));
        var where = ((at is null) ? string.Empty : Where(expression: at));

        if (input is null) {
            throw new SdfShadeException(code: (name.Contains(comparisonType: StringComparison.Ordinal, value: '.') ? "PUCK126" : "PUCK128"),
                message: $"Unknown shade input or undefined register '{name}'{where}.{DocumentNearestNames.Suggestion(name: name, candidates: m_inputs.Select(selector: i => i.Name))}");
        }
        // A surface read in the surface phase is the material's: what the row wrote, or what earlier programs of a shade list did.
        if (input.AfterSurface && (m_phase == SdfShadePhase.Surface)) {
            var material = $"material.{name[(name.IndexOf(value: '.') + 1)..]}";

            throw new SdfShadeException(code: "PUCK126", message: DiagnosticText.Compose(
                fix: (SdfShadeOps.Inputs.Any(predicate: i => (i.Name == material))
                    ? $"Read '{material}', the value the row and the earlier programs of its shade list wrote"
                    : $"Read '{name}' in the light, compose or ink phase"),
                problem: $"'{name}'{where} is read in the surface phase, which is still writing the surface"));
        }
        // A particle has no surface: its phase reads its own particle.* members, the clock and the render lanes.
        if ((m_phase == SdfShadePhase.Particle) && (input.Phase is null) && !SdfShadeOps.ReadsAnywhere(name: name)) {
            throw new SdfShadeException(code: "PUCK126", message: DiagnosticText.Compose(
                fix: "Read a particle.* member, the clock or a world render lane (lanes.world0 to lanes.world3, or lane(name))",
                problem: $"'{name}'{where} describes a surface, and the particle phase shades a particle, which has none"));
        }
        return new("input", Name: name);
    }
    private static SdfShadeExpression Literal(DocumentValue? node, SdfShadeType? expected = null) {
        if ((node is DocumentPrimitive boolean) && boolean.TryGetValue<bool>(value: out var flag)) { node = DocumentPrimitive.Create(value: (flag ? 1 : 0)); }
        // A colour literal in a shading program is light or reflectance: the display colour it spells, decoded.
        if ((node is DocumentPrimitive text) && text.TryGetValue<string>(value: out var color) && HexColor.TryParse(color: out var display, value: color)) {
            var rgb = display.ToScene().Linear;

            return new("constant", Type: SdfShadeType.Float3,
                Bits: [BitConverter.SingleToUInt32Bits(value: rgb.X), BitConverter.SingleToUInt32Bits(value: rgb.Y), BitConverter.SingleToUInt32Bits(value: rgb.Z)]);
        }
        var values = ((node is DocumentArray array) ? array.ToArray() : new[] { node });
        var type = (expected ?? ((SdfShadeType)values.Length));

        if (values.Length != SdfShadeOps.Width(type: type)) { throw new SdfShadeException(code: "PUCK127", message: DiagnosticText.Compose(fix: "Write as many components as the type takes: one for a number, three for a vector, four for a colour with alpha", problem: "A shade literal has the wrong number of components for its type")); }
        var bits = values.Select(selector: value => {
            if (!double.TryParse(s: value?.ToString(), style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var number) || !double.IsFinite(d: number)) {
                throw new SdfShadeException(code: "PUCK127", message: DiagnosticText.Compose(fix: "Write an ordinary number, a vector of numbers or a colour", problem: "A shade value is not a finite number, vector or colour"));
            }
            if (!SdfShadeOps.IsUInt(type: type)) { return BitConverter.SingleToUInt32Bits(value: ((float)number)); }
            if ((number < 0) || (number > uint.MaxValue) || (Math.Truncate(d: number) != number)) { throw new SdfShadeException(code: "PUCK127", message: DiagnosticText.Compose(fix: "Write a whole number from 0 to 4294967295", problem: "A 'uint' shade parameter is not a 32-bit unsigned integer")); }
            return ((uint)number);
        }).ToArray();

        return new("constant", Type: type, Bits: bits);
    }
    private static ExpressionNode RequireStructural(ExpressionNode expression, DocumentScope scope, IReadOnlyList<SdfShadeInput>? runtimeInputs = null) =>
        new Structural(scope: scope, visiting: new(comparer: ReferenceEqualityComparer.Instance), runtimeInputs: runtimeInputs).Apply(expression: expression);

    private sealed class RuntimeRead : Exception;
    // Reuse the language's syntax traversal and value evaluator. A let retains its lexical source for structural
    // evaluation, while the shade expression keeps binary32 folding and runtime slots for presentation arithmetic.
    private sealed class Structural(DocumentScope scope, HashSet<ExpressionNode> visiting, IReadOnlyList<SdfShadeInput>? runtimeInputs) : PuckSyntaxRewriter {
        public ExpressionNode Apply(ExpressionNode expression) => RewriteExpression(expression: expression);

        protected override ExpressionNode RewriteExpression(ExpressionNode expression) {
            if (expression is Variable) { throw new SdfShadeException(code: "PUCK130", message: DiagnosticText.Compose(fix: "Use the height's point only in the height's arithmetic", problem: "A gradient's point is used where it would shape the program (a loop range, a shape descriptor or a lane selector)")); }
            if (expression is Runtime) { throw new SdfShadeException(code: "PUCK130", message: DiagnosticText.Compose(fix: "Mark the parameter 'structural' in the template's parameter list, so the compiler knows its value", problem: "A runtime parameter is used where it would shape the program (a loop range, a shape descriptor or a lane selector)")); }
            if ((runtimeInputs is not null) && (Qualified(node: expression) is { } name) && runtimeInputs.Any(predicate: input =>
                ((input.Name == name) || IsMemberOf(member: input.Name, parent: name) || IsMemberOf(member: name, parent: input.Name)))) {
                throw new RuntimeRead();
            }
            if (expression is DocumentBoundExpression bound) { return new Structural(scope: bound.Scope, visiting: visiting, runtimeInputs: runtimeInputs).Apply(expression: bound.Source); }
            if (expression is IdentifierExpressionNode id) {
                if (scope.Locals.TryGetValue(key: id.Name, value: out var local)) { return PuckPrinter.ValueSyntax(value: local); }
                if (scope.TryGetExpression(name: id.Name, expression: out var source, lexical: out var lexical)) {
                    if (!visiting.Add(item: source!)) { throw new SdfShadeException(code: "PUCK128", message: DiagnosticText.Compose(fix: "Define the binding from other values", problem: $"The structural binding '{id.Name}' reads itself")); }
                    try { return new Structural(runtimeInputs: runtimeInputs, scope: lexical, visiting: visiting).Apply(expression: source!); } finally { visiting.Remove(item: source!); }
                }
                if (!id.Name.StartsWith(value: '`') &&
                    !id.Name.StartsWith(value: '$') &&
                    (QualifiedName.Parse(text: id.Name) is { IsQualified: true, IsWellFormed: true } path)) {
                    ExpressionNode? target = null;

                    if (scope.Locals.TryGetValue(key: path.Head, value: out var headLocal)) {
                        target = PuckPrinter.ValueSyntax(value: headLocal);
                    } else if (scope.TryGetExpression(name: path.Head, expression: out var headSource, lexical: out var headLexical)) {
                        if (!visiting.Add(item: headSource!)) { throw new SdfShadeException(code: "PUCK128", message: DiagnosticText.Compose(fix: "Define the binding from other values", problem: $"The structural binding '{id.Name}' reads itself")); }
                        try { target = new Structural(runtimeInputs: runtimeInputs, scope: headLexical, visiting: visiting).Apply(expression: headSource!); } finally { visiting.Remove(item: headSource!); }
                    }
                    if (target is not null) {
                        if (target is not (IdentifierExpressionNode or MemberAccessExpressionNode or IndexExpressionNode or CallExpressionNode or LiteralExpressionNode or ColorExpressionNode or ArrayExpressionNode or ObjectExpressionNode)) {
                            target = target with { Parenthesized = true };
                        }
                        foreach (var segment in path.Segments.Skip(count: 1)) {
                            target = new MemberAccessExpressionNode(Target: target, Member: segment, Offset: id.Offset, Length: id.Length, Line: id.Line, Column: id.Column);
                        }
                        return target;
                    }
                }
            }
            return base.RewriteExpression(expression: expression);
        }

        private static bool IsMemberOf(string member, string parent) =>
            ((member.Length > parent.Length) && (member[parent.Length] == '.') && member.StartsWith(comparisonType: StringComparison.Ordinal, value: parent));
    }
}
