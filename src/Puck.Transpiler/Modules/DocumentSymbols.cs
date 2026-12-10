using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Parsing;
using Operand = Puck.State.ExpressionSpelling;

namespace Puck.Transpiler.Modules;

/// <summary>An authored declaration or use of a compile-time name.</summary>
public readonly record struct DocumentSymbolSite(string Path, SourceSpan Span, string Kind) {
    /// <summary>Gets the name's authored range when the site spans a larger construct.</summary>
    public SourceSpan? NameSpan { get; init; }
}
/// <summary>Reads source locations from the compiler's declaration and lexical scope.</summary>
public sealed class DocumentSymbols {
    private readonly DocumentNode m_document;
    private readonly string m_path;
    private readonly DocumentScope m_scope;
    private readonly Dictionary<string, LetNode> m_constants = new(comparer: StringComparer.Ordinal);

    /// <summary>Indexes a parsed document with its library declarations already imported by <see cref="ModuleResolver"/>.</summary>
    public DocumentSymbols(DocumentNode document, string path, IDocumentVocabulary vocabulary) {
        m_document = document;
        m_path = path;
        m_scope = new DocumentScope(vocabulary: vocabulary);
        m_scope.IndexDeclarations(statements: document.Statements, bound: statement => {
            if (statement is LetNode let) { m_constants.Add(key: let.Name, value: let); }
        });
    }

    /// <summary>Returns the top-level compile-time declarations under the given name.</summary>
    public IEnumerable<DocumentSymbolSite> Definitions(string name) {
        if (Constant(name: name) is { } constant) { yield return constant; }
        if (Template(name: name) is { } template) { yield return template; }
    }

    private DocumentSymbolSite? Constant(string name) => (m_constants.TryGetValue(key: name, value: out var let)
        ? new DocumentSymbolSite(Path: (let.DefinitionPath ?? m_path), Span: let.Span, Kind: ((let.Value is FunctionExpressionNode) ? "function" : "let")) { NameSpan = let.NameSpan }
        : null);
    private DocumentSymbolSite? Template(string name) => (m_scope.Templates.TryGetValue(key: name, value: out var template)
        ? new DocumentSymbolSite(Path: (template.DefinitionPath ?? m_path), Span: template.Span, Kind: "template") { NameSpan = template.NameSpan }
        : null);

    /// <summary>Visits authored uses with their resolved definition. An expanded library keeps its own source path.</summary>
    public void VisitReferences(Action<DocumentSymbolSite, DocumentSymbolSite> visit) {
        var path = new List<SyntaxNode>();

        foreach (var statement in m_document.Statements) {
            var source = (statement switch {
                LetNode let => let.DefinitionPath,
                TemplateNode template => template.DefinitionPath,
                _ => null,
            } ?? m_path);

            Walk(enclosing: null, node: statement, source: source);
        }

        void Walk(SyntaxNode node, string source, SourceSpan? enclosing) {
            var parent = ((path.Count > 0) ? path[^1] : null);

            path.Add(item: node);
            // Symbol listings group document-grammar uses inside an interpolation at the string.
            var span = (enclosing ?? node.Span);
            var descend = true;

            switch (node) {
                case IdentifierExpressionNode identifier:
                    Read(name: identifier.Name, source: source, span: span, nameSpan: identifier.NameSpan ?? identifier.Span);
                    break;
                case MemberAccessExpressionNode access when QualifiedName.From(expression: access) is { } qualified:
                    descend = !Read(name: qualified.ToString(), source: source, span: span, nameSpan: access.NameSpan);
                    break;
                case CallExpressionNode call:
                    Call(name: call.Name, source: source, span: span, nameSpan: call.NameSpan, statement: (parent is ExpressionStatementNode));
                    break;
                case OperandExpressionNode { Syntax: { } syntax } operand:
                    WalkOperand(hidden: [], node: syntax, source: source, operand: operand);
                    break;
                case ExportNode export:
                    for (var index = 0; index < export.Names.Count; index++) {
                        Read(name: export.Names[index], source: source, span: span, nameSpan: index < export.NameSpans.Count ? export.NameSpans[index] : null);
                    }
                    break;
            }
            if (descend) {
                foreach (var child in node.Children()) {
                    Walk(enclosing: ((node is InterpolatedStringNode) ? span : enclosing), node: child, source: source);
                }
            }
            path.RemoveAt(index: (path.Count - 1));
        }

        void WalkOperand(Operand.SyntaxNode node, string source, OperandExpressionNode operand, List<string> hidden) {
            switch (node) {
                case Operand.SourceLambda lambda:
                    hidden.AddRange(collection: lambda.AdditionalParameters);
                    Within(name: lambda.Binder, body: lambda.Body);
                    hidden.RemoveRange((hidden.Count - lambda.AdditionalParameters.Count), lambda.AdditionalParameters.Count);
                    return;
                case Operand.SourceLet let:
                    WalkOperand(node: let.Value, source: source, operand: operand, hidden: hidden);
                    Within(name: let.Name, body: let.Body);
                    return;
                case Operand.SourceAccess access when QualifiedName.From(syntax: access) is { } qualified:
                    if (hidden.Contains(qualified.Head) || Read(name: qualified.ToString(), source: source, span: PuckParser.OperandNameSpan(operand, access))) { return; }
                    break;
                case Operand.SourceName { Quoted: false } name when !hidden.Contains(item: name.Name):
                    Read(name: name.Name, source: source, span: PuckParser.OperandNameSpan(operand, name));
                    break;
                case Operand.SourceCall call when !hidden.Contains(item: call.Name):
                    Call(name: call.Name, source: source, span: PuckParser.OperandNameSpan(operand, call), nameSpan: null, statement: false);
                    break;
            }
            foreach (var child in Operand.SourceChildren(node: node)) {
                WalkOperand(hidden: hidden, node: child, source: source, operand: operand);
            }

            void Within(string name, Operand.SyntaxNode body) {
                hidden.Add(item: name);
                WalkOperand(hidden: hidden, node: body, source: source, operand: operand);
                hidden.RemoveAt(index: (hidden.Count - 1));
            }
        }

        bool Read(string name, string source, SourceSpan span, SourceSpan? nameSpan = null) {
            if (SyntaxScopes.Resolve(name: name, path: path, vocabulary: m_scope.Vocabulary) is not null) { return true; }
            // A name read as a value reads its let, or the template it is a reference to (DocumentCallableReference).
            if ((Constant(name: name) ?? Template(name: name)) is not { } definition) { return false; }
            visit(definition, new DocumentSymbolSite(Path: source, Span: span, Kind: definition.Kind) { NameSpan = nameSpan });
            return true;
        }

        void Call(string name, string source, SourceSpan span, SourceSpan? nameSpan, bool statement) {
            // Statement calls can invoke templates. A call in a value position resolves a function first.
            if (statement && (Template(name: name) is { } template)) {
                visit(template, new DocumentSymbolSite(Path: source, Span: span, Kind: template.Kind) { NameSpan = nameSpan });
            } else if ((SyntaxScopes.Resolve(name: name, path: path, vocabulary: m_scope.Vocabulary) is null) && (DocumentLowering.FunctionNamed(name: name, scope: m_scope) is not null)) {
                Read(name: name, source: source, span: span, nameSpan: nameSpan);
            }
        }
    }
}
