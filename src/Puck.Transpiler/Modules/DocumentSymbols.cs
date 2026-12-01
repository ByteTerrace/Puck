using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Operand = Puck.State.ExpressionSpelling;

namespace Puck.Transpiler.Modules;

/// <summary>An authored declaration or use of a compile-time name.</summary>
public readonly record struct DocumentSymbolSite(string Path, SourceSpan Span, string Kind);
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
        ? new DocumentSymbolSite(Path: (let.DefinitionPath ?? m_path), Span: let.Span, Kind: ((let.Value is FunctionExpressionNode) ? "function" : "let"))
        : null);
    private DocumentSymbolSite? Template(string name) => (m_scope.Templates.TryGetValue(key: name, value: out var template)
        ? new DocumentSymbolSite(Path: (template.DefinitionPath ?? m_path), Span: template.Span, Kind: "template")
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
            // Interpolation holes are parsed from their own text, so their offsets are relative to the hole.
            var span = (enclosing ?? node.Span);

            switch (node) {
                case IdentifierExpressionNode identifier:
                    Read(name: identifier.Name, source: source, span: span);
                    break;
                case CallExpressionNode call:
                    Call(name: call.Name, source: source, span: span, statement: (parent is ExpressionStatementNode));
                    break;
                case OperandExpressionNode { Syntax: { } syntax, Form: not DocumentValueForm.Key }:
                    WalkOperand(hidden: [], node: syntax, source: source, span: span);
                    break;
                case ExportNode export:
                    foreach (var name in export.Names) { Read(name: name, source: source, span: span); }
                    break;
            }
            foreach (var child in node.Children()) {
                Walk(enclosing: ((node is InterpolatedStringNode) ? span : enclosing), node: child, source: source);
            }
            path.RemoveAt(index: (path.Count - 1));
        }

        void WalkOperand(Operand.SyntaxNode node, string source, SourceSpan span, List<string> hidden) {
            switch (node) {
                case Operand.SourceLambda lambda:
                    hidden.AddRange(collection: lambda.AdditionalParameters);
                    Within(name: lambda.Binder, body: lambda.Body);
                    hidden.RemoveRange((hidden.Count - lambda.AdditionalParameters.Count), lambda.AdditionalParameters.Count);
                    return;
                case Operand.SourceLet let:
                    WalkOperand(node: let.Value, source: source, span: span, hidden: hidden);
                    Within(name: let.Name, body: let.Body);
                    return;
                case Operand.SourceAccess when ((QualifiedName.From(syntax: node) is { } access) && !hidden.Contains(item: access.Head)):
                    Read(name: access.ToString(), source: source, span: span);
                    return;
                case Operand.SourceName { Quoted: false } name when !hidden.Contains(item: name.Name):
                    Read(name: name.Name, source: source, span: span);
                    break;
                case Operand.SourceCall call when !hidden.Contains(item: call.Name):
                    Call(name: call.Name, source: source, span: span, statement: false);
                    break;
            }
            foreach (var child in Operand.SourceChildren(node: node)) {
                WalkOperand(hidden: hidden, node: child, source: source, span: span);
            }

            void Within(string name, Operand.SyntaxNode body) {
                hidden.Add(item: name);
                WalkOperand(hidden: hidden, node: body, source: source, span: span);
                hidden.RemoveAt(index: (hidden.Count - 1));
            }
        }

        void Read(string name, string source, SourceSpan span) {
            var head = QualifiedName.Parse(text: name).Head;

            if (SyntaxScopes.Resolve(name: name, path: path) is not null) { return; }
            Emit(definition: (Constant(name: name) ?? ((SyntaxScopes.Resolve(name: head, path: path) is null) ? Constant(name: head) : null)), source: source, span: span);
        }

        void Call(string name, string source, SourceSpan span, bool statement) {
            // Statement calls can invoke templates. A call in a value position resolves a function first.
            if (statement && (Template(name: name) is { } template)) {
                Emit(definition: template, source: source, span: span);
            } else if ((SyntaxScopes.Resolve(name: name, path: path) is null) && (DocumentLowering.FunctionNamed(name: name, scope: m_scope) is not null)) {
                Emit(definition: Constant(name: name), source: source, span: span);
            }
        }

        void Emit(DocumentSymbolSite? definition, string source, SourceSpan span) {
            if (definition is { } target) {
                visit(target, new DocumentSymbolSite(Path: source, Span: span, Kind: target.Kind));
            }
        }
    }
}
