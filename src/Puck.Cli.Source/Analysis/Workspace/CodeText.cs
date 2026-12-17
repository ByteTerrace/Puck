using System.Text;

using Microsoft.CodeAnalysis.Text;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>The text of a tree's files as the compiler reads it. One file's text is shared by every project that compiles
/// the file, and plain ASCII, which nearly all sources are, is read in place from the tree's bytes rather than held a second
/// time as characters.</summary>
public static class CodeText {
    private static readonly CodeDerivedTable<CodeFile, SourceText> Texts = new();

    /// <summary>Reads a file's text.</summary>
    /// <param name="file">The file.</param>
    /// <returns>Its text.</returns>
    public static SourceText Of(CodeFile file) => Texts.GetValue(derive: static file => {
        var start = (file.Content.AsSpan().StartsWith(value: Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0);

        return (Ascii.IsValid(value: file.Content.AsSpan(start: start))
            ? new AsciiText(content: file.Content, start: start)
            : SourceText.From(buffer: file.Content, checksumAlgorithm: SourceHashAlgorithm.Sha256, encoding: Encoding.UTF8, length: file.Content.Length));
    }, key: file);
    /// <summary>Whether a file's bytes hold a text, wherever it stands: in code, a comment or a string.</summary>
    public static bool Spells(CodeFile file, string text) {
        Span<byte> buffer = stackalloc byte[256];

        if (!Encoding.UTF8.TryGetBytes(chars: text, bytes: buffer, bytesWritten: out var length)) { return file.Content.AsSpan().IndexOf(value: Encoding.UTF8.GetBytes(s: text)) >= 0; }
        return (file.Content.AsSpan().IndexOf(value: buffer[..length]) >= 0);
    }
    /// <summary>Whether an identifier could be written with a Unicode escape.</summary>
    public static bool HasEscapes(CodeFile file) => ((file.Content.AsSpan().IndexOf(value: "\\u"u8) >= 0) || (file.Content.AsSpan().IndexOf(value: "\\U"u8) >= 0));

    private sealed class AsciiText(byte[] content, int start) : SourceText(checksumAlgorithm: SourceHashAlgorithm.Sha256) {
        public override Encoding Encoding => Encoding.UTF8;
        public override int Length { get; } = (content.Length - start);

        public override char this[int position] => ((char)content[(start + position)]);

        public override void CopyTo(int sourceIndex, char[] destination, int destinationIndex, int count) =>
            Encoding.ASCII.GetChars(bytes: content.AsSpan(length: count, start: (start + sourceIndex)), chars: destination.AsSpan(length: count, start: destinationIndex));
    }
}
