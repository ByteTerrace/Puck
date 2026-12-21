namespace Puck.Compiler;

static partial class Told {
    /// <summary>The message and edits of a mistake that <c>Grammar.parse</c> reports.</summary>
    internal static (Message Problem, Edit[] Fix) Parser(Reported r) => (new(r.Code), []);
}
