using System.Text.Json;
using System.Text.Encodings.Web;

sealed partial class Parser(char form, int task, string source) {
    // Terminal edits should display q48<m> and -> verbatim.
    private static readonly JsonSerializerOptions Edits = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Token[] m_tokens = Lexer.Scan(source).ToArray();
    private readonly List<string> m_errors = [];
    private readonly Dictionary<string, HashSet<int>> m_tags = [];
    private readonly HashSet<string> m_names = [];
    private int m_index;
    private Token Here => m_tokens[m_index];
    private Token Last => m_tokens[m_index - 1];
    private bool A => form == 'a';
    private bool B => form == 'b';
    private bool C => form == 'c';
    private string X => task >= 5 ? "east" : "x";
    private string Wide => A ? "fixed" : B ? "fx" : "q48<m>";
    private string Small => A ? "fixed32" : B ? "fx32" : "q16<m>";
    private string Unit => A ? "" : B ? "fx" : "m";

    public List<string> Check() {
        // Resynchronize at the next declaration, never at an arbitrary token in an expression.
        Section(() => {
            Expect("module");
            Declare("module", "Mover");
            if (!A) {
                Expect("{");
            }
        }, A ? "input" : B ? "command" : "const");

        if (C) {
            Section(Constant, "state");
        } else {
            Section(() => {
                Expect(A ? "input" : "command");
                Declare("command", "stick");
                Expect(": Stick");
            }, "state");
        }
        Section(State, C ? "view" : "const");
        if (C) {
            Section(ViewType, "tick");
        } else {
            Section(Constant, "tick");
        }
        var afterTick = A ? "pass" : B ? "view" : "render_pass";
        Section(Tick, "migrate", afterTick);
        if (Here.Text == "migrate" || task == 4) {
            Section(Migration, afterTick);
        }
        if (B) {
            Section(View, "pass");
        }
        Section(Pass, "world");
        Section(Worlds, "");
        if (Here.Text != "") {
            Error(Here, "SYNTAX", "Unexpected text after the worlds.", "", m_tokens[^1]);
        }
        return m_errors;
    }

    private sealed class SyntaxFailure : Exception;

    private void Section(Action parse, params string[] next) {
        if (Here.Text == "" && m_errors.Count > 0) {
            return;
        }
        try {
            parse();
        } catch (SyntaxFailure) {
            while (Here.Text != "" && !next.Contains(Here.Text) && Here.Text != "world") {
                ++m_index;
            }
        }
    }

    private void Error(Token token, string code, string message, string fix, Token? through = null) {
        var end = (through ?? token).After;
        m_errors.Add($"slice.puck:{token}: {code} {message} fix {token}-{end} = {JsonSerializer.Serialize(fix, Edits)}");
    }

    private bool Take(string text) {
        if (Here.Text != text) {
            return false;
        }
        ++m_index;
        return true;
    }

    private void Expect(string pattern) {
        foreach (var expected in Lexer.Scan(pattern)) {
            if (expected.Text == "" || Take(expected.Text)) {
                continue;
            }
            var insert = Here.Text is "" or "}" || expected.Text is "," or ":" or ")" or "}" or "=";
            Error(insert ? Here.Before : Here, "SYNTAX", $"Expected '{expected.Text}'.",
                expected.Text + (insert ? " " : ""));
            throw new SyntaxFailure();
        }
    }

    private Token Identifier(string hint = "name") {
        if (!Here.IsName) {
            Error(Here.Before, "SYNTAX", "Expected a name.", hint + " ");
            throw new SyntaxFailure();
        }
        return m_tokens[m_index++];
    }

    private void Reference(string expected) {
        var token = Identifier(expected);
        if (token.Text != expected) {
            Error(token, "NAME", $"Expected '{expected}' here.", expected);
        }
    }

    private string Declare(string kind, string? required = null) {
        if (C && kind == "state") {
            Tag(kind);
        }
        var token = Identifier(required ?? kind);
        if (B && Tagged.Contains(kind)) {
            Tag(kind);
        } else if (B) {
            Untagged(kind);
        }
        if (required != null && required != token.Text) {
            Error(token, "NAME", $"This edit requires {kind} '{required}'.", required);
        }
        if (!m_names.Add(token.Text)) {
            Error(token, "NAME", $"Duplicate name '{token.Text}'.", token.Text + "2");
        }
        return token.Text;
    }

    // Codex's design tags these and leaves modules, constants, worlds, seats and push fields bare.
    private static readonly HashSet<string> Tagged = ["command", "state", "tick", "view", "pass", "instance", "export", "port"];

    private void Untagged(string kind) {
        if (Here.Text != "#") {
            return;
        }
        var start = Here;
        ++m_index;
        if (Here.IsNumber) {
            ++m_index;
        }
        Error(start, "TAG", $"Remove the tag: a {kind} takes none.", "", Last);
    }

    private void Tag(string kind) {
        if (!m_tags.TryGetValue(kind, out var ids)) {
            ids = [];
            m_tags.Add(kind, ids);
        }
        var fresh = 1;
        while (ids.Contains(fresh)) {
            ++fresh;
        }
        if (!Take(B ? "#" : "@")) {
            // B's tag ends the name it follows, even when the next token is on another line.
            Error(B ? Last.After : Here.Before, "TAG", $"Give the {kind} a stable id.", B ? $"#{fresh}" : $"@id({fresh}) ");
            return;
        }
        if (C) {
            Expect("id(");
        }
        if (!int.TryParse(Here.Text, out var id) || id <= 0 || !ids.Add(id)) {
            Error(Here, "TAG", $"Expected a distinct positive {kind} id.", fresh.ToString());
        }
        if (Here.Text == "") {
            throw new SyntaxFailure();
        }
        ++m_index;
        if (C) {
            Expect(")");
        }
    }

    private void Integer(string hint, string unit = "") {
        if (!Here.Text.EndsWith(unit, StringComparison.Ordinal)
            || !uint.TryParse(Here.Text.AsSpan(0, Here.Text.Length - unit.Length), out _)) {
            Error(Here, "LITERAL", $"Expected an integer{unit}.", hint + unit);
            throw new SyntaxFailure();
        }
        ++m_index;
    }

    private void Number(string suffix, bool simulation) {
        Take("-");
        var token = Here;
        if (!token.IsNumber) {
            Error(token.Before, "SYNTAX", "Expected a number.", "0" + suffix);
            throw new SyntaxFailure();
        }
        ++m_index;
        var digits = token.Text.AsSpan().IndexOfAnyExcept("0123456789.");
        var value = digits < 0 ? token.Text : token.Text[..digits];
        var actual = token.Text[value.Length..];
        if (actual != suffix) {
            var floating = simulation && actual is "f" or "f32";
            Error(token, floating ? "FLOAT" : "LITERAL",
                floating ? "Use fixed point in simulation." : $"Expected a value like 0{suffix}.", value + suffix);
        }
    }
}
