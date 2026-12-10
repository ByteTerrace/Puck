using System.Globalization;
using System.Text;
using Puck.Transpiler.Ast;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.Transpiler.Lowering;

// One expression a document `let` carries into places of a kind (DocumentLowering.ClosedArithmetic), in the scope it is
// written in: the let's own expression, or one element of the compile-time array or record the let is written as
// (DocumentLowering.WrittenElements). The program it closes into and the elements it is written as are kept here for the
// compilation, so a let is closed once however many places of a kind, declarations, template expansions and importing
// documents read it, and its closing is charged once.
//
// What makes a kept program safe to share: it has no kind, and nothing it is closed from changes between readers. A
// let's scope binds no locals and its binding memo (DocumentScope.WrittenBinding) is the one its value is kept in; an
// element's scope is its own (Scope, marked with this record) and binds only the element's lambda parameters; and the
// closing runs at no position with no value location, as the let's value is evaluated (DocumentLowering.CloseWritten).
// A reader that takes a kept program notes it as a read a later compile proves by closing again
// (DocumentKeptEvaluations.NoteProgram), never by the reads the first closing made.
internal sealed class DocumentWritten {
    private bool m_closed;
    private Syntax.SyntaxNode? m_program;
    private DocumentDepth m_programHeight;
    private bool m_listed;
    private bool m_array;
    private DocumentLowering.WrittenElement[]? m_elements;
    private DocumentDepth m_listHeight;
    // The leaves (calls the closing reads as the numbers they evaluate to) the element's value evaluation found in its
    // scope, each as its closed program, until the element is closed: the closing takes them rather than evaluating
    // them again. Kept only for an element a value evaluation lists (DocumentBuiltins.Map), made on its first leaf.
    private readonly bool m_taps;
    private List<(ExpressionNode Leaf, Syntax.SyntaxNode Program)>? m_leaves;

    public DocumentWritten(string name, string path, long serial, ExpressionNode expression, DocumentScope scope, string key = "", bool taps = false) {
        Name = name;
        Path = path;
        Serial = serial;
        Expression = expression;
        Scope = scope;
        Key = key;
        m_taps = taps;
    }

    // The let's name, as the reader that first closed it read it.
    public string Name { get; }
    // The keys from the let's value to this element, each spelled by Child; empty for the let itself.
    public string Path { get; }
    // The serial of the binding frame that holds the let (DocumentBindings), which a read of it is judged by.
    public long Serial { get; }
    public ExpressionNode Expression { get; }
    public DocumentScope Scope { get; }
    // The element's key in its collection's value: an index for an array, a member name for a record.
    public string Key { get; }

    // Appends one key to a path: its length and then its text, so no key's text can be read as a separator.
    public static string Child(string path, string key) =>
        string.Concat(str0: path, str1: key.Length.ToString(provider: CultureInfo.InvariantCulture), str2: ":", str3: key);
    // The keys a path holds, in order; null when the text is no path Child spelled.
    public static List<string>? Keys(string path) {
        var keys = new List<string>();

        for (var at = 0; (at < path.Length);) {
            var colon = path.IndexOf(value: ':', startIndex: at);

            if ((colon < 0) || !int.TryParse(s: path.AsSpan(start: at, length: (colon - at)), style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var length) ||
                (length > (path.Length - colon - 1))) {
                return null;
            }
            keys.Add(item: path.Substring(startIndex: (colon + 1), length: length));
            at = (colon + 1 + length);
        }
        return keys;
    }
    // The digest a read of a program is proved by: equal exactly when the printed programs are, and apart from no program.
    public static UInt128 Digest(Syntax.SyntaxNode? program) =>
        DocumentCatalogDigests.Text(text: ((program is null) ? null : Syntax.PrintSyntax(atom: static index => new StringBuilder(value: "#").Append(value: index).ToString(), syntax: program)));

    public bool TryGetProgram(out Syntax.SyntaxNode? program, out DocumentDepth height) {
        (program, height) = (m_program, m_programHeight);
        return m_closed;
    }
    public void SetProgram(Syntax.SyntaxNode? program, DocumentDepth height) {
        if (DocumentKeptEvaluations.Proving) {
            DocumentKeptEvaluations.NoteProofMutation(owner: this, restore: static (owner, _, _, _) => ((DocumentWritten)owner).m_closed = false);
        } else {
            m_leaves = null;
        }
        (m_closed, m_program, m_programHeight) = (true, program, height);
    }
    // Whether a value evaluation is listing the element's leaves (Tap).
    public bool Taps => (m_taps && !m_closed);
    public void Tap(ExpressionNode leaf, Syntax.SyntaxNode program) {
        if (!TryGetLeaf(leaf: leaf, program: out _)) { (m_leaves ??= []).Add(item: (leaf, program)); }
    }
    public bool TryGetLeaf(ExpressionNode leaf, out Syntax.SyntaxNode program) {
        if (m_leaves is { } leaves) {
            foreach (var held in leaves) {
                if (ReferenceEquals(objA: held.Leaf, objB: leaf)) {
                    program = held.Program;
                    return true;
                }
            }
        }
        program = null!;
        return false;
    }
    public bool Listed => m_listed;
    // The elements in the value's order, each in its own scope marked with its kept record (DocumentScope.Written); null
    // when the expression is not written one by one.
    public bool TryGetElements(out bool array, out DocumentLowering.WrittenElement[]? elements, out DocumentDepth height) {
        (array, elements, height) = (m_array, m_elements, m_listHeight);
        return m_listed;
    }
    public void SetElements(bool array, DocumentLowering.WrittenElement[]? elements, DocumentDepth height) {
        if (DocumentKeptEvaluations.Proving) {
            DocumentKeptEvaluations.NoteProofMutation(owner: this, restore: static (owner, _, _, _) => ((DocumentWritten)owner).m_listed = false);
        }
        (m_listed, m_array, m_elements, m_listHeight) = (true, array, elements, height);
    }
}
