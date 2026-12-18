using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

using Microsoft.CodeAnalysis.Text;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>The text of a tree's files as the compiler reads it. One file's text is shared by every project that compiles
/// the file, and plain ASCII, which nearly all sources are, is read in place from the tree's bytes rather than held a second
/// time as characters.</summary>
public static partial class CodeText {
    private static readonly CodeDerivedTable<CodeFile, SourceText> Texts = new();
    private static readonly CodeDerivedTable<CodeFile, string> Spellings = new();

    /// <summary>Reads a file's text.</summary>
    /// <param name="file">The file.</param>
    /// <returns>Its text.</returns>
    public static SourceText Of(CodeFile file) => Texts.GetValue(derive: static file => {
        var start = (file.Content.AsSpan().StartsWith(value: Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0);

        return (Ascii.IsValid(value: file.Content.AsSpan(start: start))
            ? new AsciiText(content: file.Content, start: start)
            : SourceText.From(buffer: file.Content, checksumAlgorithm: SourceHashAlgorithm.Sha256, encoding: Encoding.UTF8, length: file.Content.Length));
    }, key: file);
    /// <summary>Whether a file could spell a text, either literally or as a C# identifier.</summary>
    public static bool Spells(CodeFile file, string text) {
        Span<byte> buffer = stackalloc byte[256];

        var literal = (Encoding.UTF8.TryGetBytes(bytes: buffer, bytesWritten: out var length, chars: text)
            ? file.Content.AsSpan().IndexOf(value: buffer[..length])
            : file.Content.AsSpan().IndexOf(value: Encoding.UTF8.GetBytes(s: text)));

        return ((literal >= 0) || Spellings.GetValue(derive: Alternate, key: file).Contains(comparisonType: StringComparison.Ordinal, value: text));
    }

    // Match inside inactive branches and documentation too. Retain another spelling only for files
    // that need it. An escape in a string need not make the project a candidate for every name.
    [GeneratedRegex(pattern: @"\\(?:u[0-9a-fA-F]{4}|U[0-9a-fA-F]{8})|\p{Cf}")]
    private static partial Regex IdentifierEscape();
    private static string Alternate(CodeFile file) {
        ReadOnlySpan<byte> bytes = file.Content;

        if (HasNoAlternateSpelling(bytes: bytes)) { return string.Empty; }
        var source = Of(file: file);
        var original = source.ToString();
        var decoded = IdentifierEscape().Replace(input: original, evaluator: static match => {
            if (match.Length == 1) { return string.Empty; }
            var code = uint.Parse(s: match.ValueSpan[2..], style: NumberStyles.HexNumber, provider: CultureInfo.InvariantCulture);

            if (!Rune.TryCreate(result: out var rune, value: code)) { return match.Value; }
            return ((Rune.GetUnicodeCategory(value: rune) == UnicodeCategory.Format) ? string.Empty : rune.ToString());
        });

        return (((source.Encoding?.CodePage == Encoding.UTF8.CodePage) && ReferenceEquals(objA: decoded, objB: original)) ? string.Empty : decoded);
    }
    private static bool HasNoAlternateSpelling(ReadOnlySpan<byte> bytes) {
        if ((bytes.IndexOf(value: "\\u"u8) >= 0) || (bytes.IndexOf(value: "\\U"u8) >= 0)) { return false; }
        if (bytes.StartsWith(value: Encoding.UTF8.Preamble)) { bytes = bytes[Encoding.UTF8.Preamble.Length..]; }
        if (!System.Text.Unicode.Utf8.IsValid(value: bytes)) { return false; }
        while (!bytes.IsEmpty) {
            var next = bytes.IndexOfAnyInRange(highInclusive: byte.MaxValue, lowInclusive: ((byte)0x80));

            if (next < 0) { return true; }
            bytes = bytes[next..];
            if ((Rune.DecodeFromUtf8(bytesConsumed: out var consumed, result: out var rune, source: bytes) != System.Buffers.OperationStatus.Done) ||
                (Rune.GetUnicodeCategory(value: rune) == UnicodeCategory.Format)) { return false; }
            bytes = bytes[consumed..];
        }
        return true;
    }

    private sealed class AsciiText(byte[] content, int start) : SourceText(checksumAlgorithm: SourceHashAlgorithm.Sha256) {
        public override Encoding Encoding => Encoding.UTF8;
        public override int Length { get; } = (content.Length - start);

        public override char this[int position] => ((char)content[(start + position)]);

        public override void CopyTo(int sourceIndex, char[] destination, int destinationIndex, int count) =>
            Encoding.ASCII.GetChars(bytes: content.AsSpan(length: count, start: (start + sourceIndex)), chars: destination.AsSpan(length: count, start: destinationIndex));
    }
}
