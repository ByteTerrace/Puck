namespace Puck.Bindings;

/// <summary>What of a file of ours stands for what of the source, where the code itself does not say so.</summary>
public sealed class Paired(string path, string system) {
    public string Path { get; } = path;
    public string System { get; } = system;
    /// <summary>The official names of a function of ours, or none with the reason why nothing is compared.</summary>
    public Dictionary<string, (string[] Real, string? Why)> Functions { get; } = new(StringComparer.Ordinal);
    /// <summary><c>Longer</c> says that the last member goes on past the struct of the source.</summary>
    public List<(string Ours, string Theirs, List<(string Ours, string Theirs)> Members, bool Longer)> Structs { get; } = [];
    /// <summary><c>Room</c> says that ours is the size of a buffer, which may be larger.</summary>
    public List<(string Sum, string Piece, bool Room)> Numbers { get; } = [];
    public List<(string What, string Why)> Left { get; } = [];
}

/// <summary>Reads <c>pairs.txt</c>, whose head says how it is written.</summary>
public static class Pairs {
    public static (List<Paired> Files, Dictionary<string, string[]> Headers) Read(string path) {
        var (files, headers) = (new List<Paired>(), new Dictionary<string, string[]>(StringComparer.Ordinal));
        var number = 0;
        foreach (var whole in File.ReadLines(path)) {
            number++;
            var line = whole.Trim();
            if (line.Length == 0 || line[0] == '#') {
                continue;
            }
            var (word, rest) = Cut(line, ' ');
            BindingFailure Wrong(string why) => new($"{path}:{number}: {why}: `{line}`");
            var file = files.LastOrDefault();
            if (word is not ("headers" or "file") && file is null) {
                throw Wrong("Nothing stands before the first `file`");
            }
            switch (word) {
                case "headers":
                    headers.Add(Cut(rest, ' ').Item1, Cut(rest, ' ').Item2.Split(' '));
                    break;
                case "file":
                    files.Add(new(Cut(rest, ' ').Item2, Cut(rest, ' ').Item1));
                    break;
                case "function" when Cut(rest, '=') is var (ours, real):
                    file!.Functions.Add(ours, real.StartsWith("none, ", StringComparison.Ordinal) ? ([], real[6..]) : (real.Split("; "), null));
                    break;
                case "struct" or "longer" when Cut(rest, '=') is var (ours, more) && Cut(more, ':') is var (theirs, members):
                    file!.Structs.Add((ours, theirs, [.. members.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(m => Cut(m, '='))], word == "longer"));
                    break;
                case "number" or "room" when Cut(rest, ':') is var (sum, piece):
                    if (!Ours.Marked().IsMatch(piece)) {
                        throw Wrong("One number of the piece stands in <>");
                    }
                    file!.Numbers.Add((sum, piece, word == "room"));
                    break;
                case "left" when Cut(rest, ':') is var (what, why):
                    file!.Left.Add((what, why));
                    break;
                default: throw Wrong("Unknown line");
            }
        }
        return (files, headers);
    }

    static (string, string) Cut(string text, char at) => text.IndexOf(at) is var i and >= 0 ? (text[..i].Trim(), text[(i + 1)..].Trim()) : (text, "");
}
