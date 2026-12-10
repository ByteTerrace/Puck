using System.Text.Json.Nodes;
using Puck.Abstractions.Collections;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Units;

namespace Puck.Transpiler.Lowering;

internal readonly record struct DocumentBindingKey(ByReference<ExpressionNode> Expression, string? Field, FieldUnit? Destination, object? Position = null);
internal readonly record struct DocumentBindingValue(JsonNode? Node, DocumentDepth Height);

// A by-need parameter typically has one reader. Hold that read inline and index only additional destinations.
internal sealed class DocumentBindingMemo {
    private DocumentBindingKey m_key;
    private DocumentBindingValue m_value;
    private Dictionary<DocumentBindingKey, DocumentBindingValue>? m_more;
    // Each let's closing into places of a kind (DocumentWritten), by its expression: kept beside its value, under the
    // same scope rules, so it is shared by the same readers.
    private Dictionary<ByReference<ExpressionNode>, DocumentWritten>? m_written;

    public DocumentWritten? WrittenOf(ExpressionNode expression) => ((m_written?.TryGetValue(key: expression, value: out var written) == true) ? written : null);
    public DocumentWritten Written(ExpressionNode expression, string name, long serial, DocumentScope scope) {
        if ((m_written ??= new()).TryGetValue(key: expression, value: out var written)) { return written; }
        written = new DocumentWritten(expression: expression, name: name, path: string.Empty, scope: scope, serial: serial);
        if (DocumentKeptEvaluations.Proving) { DocumentKeptEvaluations.NoteProofInsertion(table: m_written, key: new ByReference<ExpressionNode>(value: expression)); }
        m_written[expression] = written;
        return written;
    }

    public bool TryGetValue(DocumentBindingKey key, out DocumentBindingValue value) {
        if ((m_value.Height.Bindings != 0) && (m_key == key)) {
            value = m_value;
            return true;
        }
        value = default;
        return (m_more?.TryGetValue(key: key, value: out value) == true);
    }

    public void Set(DocumentBindingKey key, DocumentBindingValue value) {
        if ((m_value.Height.Bindings == 0) || (m_key == key)) {
            if (DocumentKeptEvaluations.Proving) {
                DocumentKeptEvaluations.NoteProofMutation(owner: this, previous: m_value,
                    restore: static (owner, _, previous, _) => {
                        var memo = (DocumentBindingMemo)owner;

                        memo.m_value = (DocumentBindingValue)previous!;
                        if (memo.m_value.Height.Bindings == 0) { memo.m_key = default; }
                    });
            }
            (m_key, m_value) = (key, value);
            return;
        }
        if (m_more is null) {
            if (DocumentKeptEvaluations.Proving) {
                DocumentKeptEvaluations.NoteProofMutation(owner: this, restore: static (owner, _, _, _) => ((DocumentBindingMemo)owner).m_more = null);
            }
            m_more = [];
        } else if (DocumentKeptEvaluations.Proving) {
            DocumentKeptEvaluations.NoteProofAssignment(table: m_more, key: key);
        }
        m_more[key] = value;
    }
}
