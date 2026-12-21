namespace Puck.Compiler;

/// <summary>One mistake as the lexer or parser in Puck reports it (<c>Words.Diag</c>), with its span in characters of the source text.</summary>
/// <param name="What">Which message of <paramref name="Code"/>, 0 where there is one.</param>
/// <param name="A">The first number that the message names: an offset in bytes of UTF-8, a count or the number of a keyword, as the message says.</param>
/// <param name="B">The second number.</param>
/// <param name="Chars">The character at a byte offset of the source in UTF-8, for an <paramref name="A"/> or <paramref name="B"/> that is an offset.</param>
internal readonly record struct Reported(Source Source, IReadOnlyList<Token> Tokens, string Code, int What, Span Span, uint A, uint B, Func<uint, int> Chars);

/// <summary>
/// The words of each message that the lexer and parser in Puck report by number, and the edits that mend it.
/// They move into a table of <c>src/compiler</c> once tables hold text.
/// </summary>
static partial class Told;
