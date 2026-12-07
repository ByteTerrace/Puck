using System.Text.Json.Nodes;
using Puck.Abstractions.Collections;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Units;

namespace Puck.Transpiler.Lowering;

internal readonly record struct DocumentBindingKey(ByReference<ExpressionNode> Expression, string? Field, FieldUnit? Destination, object? Position = null);
internal readonly record struct DocumentBindingValue(JsonNode? Node, int Height);

// A by-need parameter typically has one reader. Hold that read inline and index only additional destinations.
internal sealed class DocumentBindingMemo {
    private DocumentBindingKey m_key;
    private DocumentBindingValue m_value;
    private Dictionary<DocumentBindingKey, DocumentBindingValue>? m_more;

    public bool TryGetValue(DocumentBindingKey key, out DocumentBindingValue value) {
        if ((m_value.Height != 0) && (m_key == key)) {
            value = m_value;
            return true;
        }
        value = default;
        return (m_more?.TryGetValue(key: key, value: out value) == true);
    }

    public void Set(DocumentBindingKey key, DocumentBindingValue value) {
        if ((m_value.Height == 0) || (m_key == key)) {
            if (DocumentKeptEvaluations.Proving) {
                DocumentKeptEvaluations.NoteProofMutation(owner: this, previous: m_value.Node, serial: m_value.Height,
                    restore: static (owner, _, previous, height) => {
                        var memo = (DocumentBindingMemo)owner;

                        if (height == 0) { memo.m_key = default; }
                        memo.m_value = new(Node: (JsonNode?)previous, Height: (int)height);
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
