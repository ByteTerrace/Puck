using System.Globalization;
using System.Text.RegularExpressions;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// The programs of design/views/wrong, each of which would reach memory that is not its own, or have a tick answer by an address. The first line of
/// each says what becomes of it: refused, by its code and no other, or run, with an answer that only a check can give.
/// </summary>
public static unsafe partial class ViewLaws {
    static string Wrong => Path.Combine(Paths.Root, "design", "views", "wrong");

    [GeneratedRegex(@"^// (?:refused (?<code>[A-Z]\d{3})(?:, [^:]*)?|gives 0: wrong\((?<args>[^)]*)\)): \S")]
    private static partial Regex Verdict();

    [LawSource]
    public static IEnumerable<Law> WrongViews() =>
        Directory.GetFiles(Wrong, "*.puck").Order(StringComparer.Ordinal).Select(f => new Law($"front/wrong-views/{Path.GetFileNameWithoutExtension(f)}", () => Hold(f)));

    static void Hold(string file) {
        var text = File.ReadAllText(file).ReplaceLineEndings("\n");
        var verdict = Verdict().Match(text);
        Assert.True(verdict.Success, $"{Path.GetFileName(file)} begins with '// refused <code>: why' or '// gives 0: wrong(<arguments>): why'");
        var c = new Session().Compile([new Source(Path.GetFileName(file), text)], false);
        var said = string.Join("\n", c.Diagnostics);
        if (verdict.Groups["code"] is { Success: true } code) {
            Assert.True(!c.Succeeded, $"it checks, and it is wrong:\n{text}");
            Assert.True(c.Diagnostics.All(d => d.Code == code.Value), $"it is refused as {code.Value} and nothing else, and the compiler says:\n{said}");
            return;
        }
        Assert.True(c.Succeeded, $"it checks, and its check answers when it runs:\n{said}");
        using var native = Native.Load(c.Modules["Wrong"].Pir!, ["wrong"]);
        // An argument is a number, or 'bytes n' or 'bytes n at k': a view of n bytes that begins k past a multiple of 16.
        var room = stackalloc ulong[8];
        var at = ((nint)room + 15) / 16 * 16;
        new Span<byte>((void*)at, 40).Fill(0xFF);
        var given = verdict.Groups["args"].Value.Split(", ", StringSplitOptions.RemoveEmptyEntries).SelectMany(a => a.Split(' ') switch {
            ["bytes", var n] => new[] { (long)at, long.Parse(n, CultureInfo.InvariantCulture) },
            ["bytes", var n, "at", var k] => [at + int.Parse(k, CultureInfo.InvariantCulture), long.Parse(n, CultureInfo.InvariantCulture)],
            _ => [(long)ulong.Parse(a, CultureInfo.InvariantCulture)],
        }).ToArray();
        Assert.Equal(0L, native.Call("wrong", given), $"what it gives:\n{text}");
    }
}
