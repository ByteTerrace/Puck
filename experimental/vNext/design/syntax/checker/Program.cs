using System.Text.Json;
using System.Text.RegularExpressions;

if (args.Length is < 2 or > 3 || args[0] is not ("a" or "b" or "c")) {
    Console.Error.WriteLine("usage: dotnet Syntax.dll <a|b|c> <T1..T6 folder> [attempts.jsonl]");
    return 2;
}
var folder = new DirectoryInfo(args[1]);
var name = folder.Name.ToUpperInvariant();
if (name is not ['T', >= '1' and <= '6']) {
    Console.Error.WriteLine("Pass the folder for this edit, for example T3.");
    return 2;
}

var file = Path.Combine(folder.FullName, "slice.puck");
var source = File.Exists(file) ? File.ReadAllText(file) : "";
var errors = new Parser(args[0][0], name[1] - '0', source).Check();
if (args.Length == 3) {
    // Append inside the writable trial folder so sandboxed authors get the same transcript.
    var attempt = new { form = args[0], task = name, folder = folder.FullName, source, errors };
    File.AppendAllText(args[2], JsonSerializer.Serialize(attempt) + "\n");
}
foreach (var error in errors) {
    Console.WriteLine(error);
}
if (errors.Count != 0) {
    return 1;
}
Console.WriteLine("ok");
return 0;

readonly record struct Token(string Text, int Line, int Column) {
    public Token Before => new("", Line, Column);
    public Token After => new("", Line, Column + Text.Length);
    public bool IsName => Text.Length > 0 && (char.IsAsciiLetter(Text[0]) || Text[0] == '_');
    public bool IsNumber => Text.Length > 0 && char.IsAsciiDigit(Text[0]);
    public override string ToString() => $"{Line}:{Column}";
}

static class Lexer {
    // Preserve every unknown character as a token so nothing invalid can disappear.
    private static readonly Regex Pieces = new(
        @"[A-Za-z_][A-Za-z_0-9]*|[0-9]+(?:\.[0-9]+)?[a-zA-Z_0-9]*|->|::|\n|[^\s]",
        RegexOptions.CultureInvariant);

    public static IEnumerable<Token> Scan(string source) {
        var line = 1;
        var start = 0;
        foreach (Match match in Pieces.Matches(source)) {
            if (match.Value == "\n") {
                ++line;
                start = match.Index + 1;
            } else {
                yield return new(match.Value, line, match.Index - start + 1);
            }
        }
        yield return new("", line, source.Length - start + 1);
    }
}
