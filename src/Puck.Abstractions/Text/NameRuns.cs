using System.Text;

namespace Puck.Abstractions.Text;

/// <summary>Joins names for a reader of console output, collapsing each run of three or more consecutive names that
/// differ only in a contiguous ascending integer between the same prefix and suffix (a family's members,
/// <c>piece0</c> … <c>piece11(member)</c>) into one spelling, <c>piece{0..11}(member)</c>.</summary>
/// <remarks>The integer is a name's last run of digits. A number written with a leading zero, or too long for a
/// <see cref="long"/>, is never collapsed, so every name the spelling stands for can be written back exactly.</remarks>
public static class NameRuns {
    // Shorter runs read as plainly listed as collapsed.
    private const int MinimumRun = 3;

    /// <summary>Appends <paramref name="names"/> to <paramref name="text"/> in order, separated by
    /// <paramref name="separator"/>, with each run collapsed.</summary>
    /// <param name="text">The builder the spelling is appended to.</param>
    /// <param name="names">The names, in the order they are listed.</param>
    /// <param name="separator">The text between two entries.</param>
    public static void Append(StringBuilder text, IReadOnlyList<string> names, string separator = ",") {
        ArgumentNullException.ThrowIfNull(argument: text);
        ArgumentNullException.ThrowIfNull(argument: names);

        for (var index = 0; (index < names.Count);) {
            if (index > 0) { text.Append(value: separator); }

            var end = RunEnd(names: names, start: index);

            if ((end - index) >= MinimumRun) {
                var (prefix, first, suffix) = Split(name: names[index])!.Value;

                text.Append(value: prefix).Append(value: '{').Append(value: first).Append(value: "..").Append(value: (first + (end - index - 1))).Append(value: '}').Append(value: suffix);
                index = end;
            } else {
                text.Append(value: names[index]);
                index++;
            }
        }
    }
    /// <summary>Returns <paramref name="names"/> joined as <see cref="Append"/> spells them.</summary>
    /// <param name="names">The names, in the order they are listed.</param>
    /// <param name="separator">The text between two entries.</param>
    /// <returns>The joined spelling.</returns>
    public static string Join(IReadOnlyList<string> names, string separator = ",") {
        var text = new StringBuilder();

        Append(names: names, separator: separator, text: text);
        return text.ToString();
    }
    // The index one past the run that starts at `start`: the names after it continue its prefix, suffix and count.
    private static int RunEnd(IReadOnlyList<string> names, int start) {
        if (Split(name: names[start]) is not var (prefix, number, suffix)) { return (start + 1); }

        var end = (start + 1);

        while ((end < names.Count) && (Split(name: names[end]) is var (nextPrefix, next, nextSuffix)) && (next == (number + (end - start))) &&
            string.Equals(a: nextPrefix, b: prefix, comparisonType: StringComparison.Ordinal) && string.Equals(a: nextSuffix, b: suffix, comparisonType: StringComparison.Ordinal)) {
            end++;
        }
        return end;
    }
    // A name around its last run of digits, or null when it has none, writes it with a leading zero, or overflows.
    private static (string Prefix, long Number, string Suffix)? Split(string name) {
        var last = -1;

        for (var index = (name.Length - 1); (index >= 0); index--) {
            if (char.IsAsciiDigit(c: name[index])) { last = index; break; }
        }
        if (last < 0) { return null; }

        var first = last;

        while ((first > 0) && char.IsAsciiDigit(c: name[first - 1])) { first--; }

        var digits = name.AsSpan(start: first, length: (last - first + 1));

        if (((digits.Length > 1) && (digits[0] == '0')) || !long.TryParse(s: digits, style: System.Globalization.NumberStyles.None, provider: System.Globalization.CultureInfo.InvariantCulture, result: out var number)) {
            return null;
        }
        return (name[..first], number, name[(last + 1)..]);
    }
}
