namespace Puck.Compiler;

static partial class Told {
    /// <summary>The message and edits of a mistake that <c>Words.scan</c> reports.</summary>
    internal static (Message Problem, Edit[] Fix) Lexer(Reported r) => (new(r.Code), []);
}
