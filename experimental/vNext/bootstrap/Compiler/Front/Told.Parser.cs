namespace Puck.Compiler;

static partial class Told {
    /// <summary>
    /// What a message names where something is missing or does not belong, in the order of <c>Expected</c> in <c>src/compiler/grammar.puck</c>:
    /// a thing whose name is wanted with an example of one, or what is expected with what an edit writes.
    /// </summary>
    static readonly (string Said, string Insert, bool Names)[] Expected = [
        ("", "", false),  // token
        ("the module", "Main", true),  // n_module
        ("the interface", "Os", true),  // n_interface
        ("the imported module", "Other", true),  // n_import
        ("the input", "stick", true),  // n_input
        ("the `workload` block", "walking", true),  // n_workload
        ("the script", "knock", true),  // n_script
        ("the cell", "context", true),  // n_cell
        ("the random source", "sea", true),  // n_random
        ("the constant", "value", true),  // n_constant
        ("the type parameter", "T", true),  // n_type_parameter
        ("the struct", "Record", true),  // n_struct
        ("the field", "field", true),  // n_field
        ("the member", "member", true),  // n_member
        ("the enum", "Kind", true),  // n_enum
        ("the value", "value", true),  // n_value
        ("the parameter", "x", true),  // n_parameter
        ("the calling convention (`c`, `win64`, `sysv`, or `puck`)", "win64", true),  // n_convention
        ("the function", "f", true),  // n_function
        ("the foreign function", "Function", true),  // n_foreign_function
        ("the pass", "draw", true),  // n_pass
        ("the pass kind", "graphics", true),  // n_pass_kind
        ("the vertex position output", "position", true),  // n_vertex_position
        ("the interpolated output", "ink", true),  // n_interpolated
        ("the fragment color output", "color0", true),  // n_fragment_color
        ("the fragment position output", "position", true),  // n_fragment_position
        ("the stage output", "position", true),  // n_vertex_output
        ("the stage output", "color0", true),  // n_fragment_output
        ("the instance count label", "instances", true),  // n_instances
        ("the node", "Main", true),  // n_node
        ("the world", "Main", true),  // n_world
        ("the platform", "windows", true),  // n_platform
        ("the seat", "pad", true),  // n_seat
        ("the port", "link", true),  // n_port
        ("the sending world", "World", true),  // n_sending_world
        ("its export", "intent", true),  // n_its_export
        ("the export", "drive", true),  // n_export
        ("the instance", "Module", true),  // n_instance
        ("the module", "Module", true),  // n_instance_module
        ("the budget name", "cpu", true),  // n_budget
        ("the device profile", "deck", true),  // n_profile
        ("the module's type", "Type", true),  // n_module_type
        ("the type of a member's name", "Id", true),  // n_member_id_type
        ("the value", "x", true),  // n_local
        ("the member's name", "id", true),  // n_member_name
        ("the loop's counter", "i", true),  // n_counter
        ("the payload binding", "value", true),  // n_payload
        ("a raw module", "name", true),  // l_raw_module
        ("a type or type group", "name", true),  // l_type_group
        ("a lane", "name", true),  // l_lane
        ("an enum variant", "name", true),  // l_variant
        ("a retired field", "name", true),  // l_retired_field
        ("a retired member", "name", true),  // l_retired_member
        ("the script's earlier name", "name", true),  // l_script_earlier
        ("the source's earlier name", "name", true),  // l_source_earlier
        ("the field's earlier name", "name", true),  // l_field_earlier
        ("the member's earlier name", "name", true),  // l_member_earlier
        ("the value's earlier name", "name", true),  // l_value_earlier
        ("the export's earlier name", "name", true),  // l_export_earlier
        ("the instance's earlier name", "name", true),  // l_instance_earlier
        ("a type", "fixed64", false),  // e_type
        ("a value", "0", false),  // e_value
        ("a member name", "x", false),  // e_member_name
        ("'..='", "..=", false),  // x_inclusive
        ("'\"symbol\"'", "\"symbol\"", false),  // x_symbol
        ("'\"GLIBC_2.34\"'", "\"GLIBC_2.34\"", false),  // x_glibc
        ("'60'", "60", false),  // x_sixty
        ("'4'", "4", false),  // x_four
        ("'1'", "1", false),  // x_one
        ("a function declaration (`fn name(...) -> type`)", "", false),  // s_function
        ("a module item", "", false),  // s_module_item
        ("a state field (`name: type = default`)", "", false),  // s_state_field
        ("a struct member (`name: type` or `name: type = default`)", "", false),  // s_struct_member
        ("an enum variant (`name` or `name = number`)", "", false),  // s_enum_variant
        ("a parameter (`name: type`)", "", false),  // s_parameter
        ("a foreign function (`fn Name(...) -> type`)", "", false),  // s_foreign
        ("a budget entry (`name amount unit`)", "", false),  // s_budget
        ("a statement", "", false),  // s_statement
        ("a variant name or `else`", "", false),  // s_variant_or_else
        ("a value", "", false),  // s_value
        ("`module`, `interface`, `world`, or `node`", "", false),  // p_top
        ("a module item or top-level declaration", "", false),  // p_item
        ("an exportable declaration", "", false),  // p_exportable
        ("`vertex`, `fragment`, `kernel` or `draw`", "", false),  // p_pass
        ("a declaration or instance", "", false),  // p_plan
        ("an operator", "", false),  // p_operator
        ("'from'", "from", false),  // k_from
    ];

    static readonly string[] Keywords = ["", "let", "var", "if", "then", "else", "for", "in", "while", "bound", "unbounded", "return", "break", "continue", "true", "false", "null", "not", "and", "or", "old", "match", "module", "interface", "world", "node", "raw", "import", "input", "state", "random", "const", "struct", "enum", "flags", "begin", "tick", "migrate", "fn", "positional", "export", "foreign", "cell", "entry", "pass", "example", "property", "workload", "rate", "seat", "port", "budget", "os", "worlds", "retiring", "vertex", "fragment", "draw", "unsigned", "signed", "wide", "unit", "bench", "benchmark", "usual", "typical", "profile", "script", "kernel"];

    static readonly string[] Tops = ["module", "interface", "world", "node"];
    static readonly string[] WorldItems = ["rate", "seat", "port", "export", "budget"];
    static readonly string[] NodeItems = ["os", "rate", "worlds", "retiring", "entry", "budget"];
    static readonly string[] Stages = ["vertex", "fragment", "kernel", "draw"];
    /// <summary>The deepest nesting that the parser follows (<c>max_depth</c> in <c>grammar.puck</c>).</summary>
    const int MaxDepth = 200;

    /// <summary>How a token of each kind is written, for a message that expects one.</summary>
    static string Spelling(TokenKind kind) => kind switch {
        TokenKind.OpenParen => "(", TokenKind.CloseParen => ")", TokenKind.OpenBrace => "{", TokenKind.CloseBrace => "}", TokenKind.OpenBracket => "[", TokenKind.CloseBracket => "]",
        TokenKind.Comma => ",", TokenKind.Colon => ":", TokenKind.Semicolon => ";", TokenKind.Dot => ".", TokenKind.Range => "..", TokenKind.Inclusive => "..=", TokenKind.Ellipsis => "...",
        TokenKind.Arrow => "->", TokenKind.At => "@", TokenKind.Question => "?", TokenKind.Assign => "=", TokenKind.Equal => "==", TokenKind.NotEqual => "!=", TokenKind.Less => "<",
        TokenKind.LessEqual => "<=", TokenKind.Greater => ">", TokenKind.GreaterEqual => ">=", TokenKind.ShiftLeft => "<<", TokenKind.ShiftRight => ">>", TokenKind.Plus => "+",
        TokenKind.Minus => "-", TokenKind.Star => "*", TokenKind.Slash => "/", TokenKind.Percent => "%", TokenKind.Ampersand => "&", TokenKind.Pipe => "|", TokenKind.Caret => "^",
        TokenKind.Tilde => "~", TokenKind.Name => "name", TokenKind.Number => "0", TokenKind.String => "\"\"", _ => "",
    };

    static bool Opens(TokenKind kind) => kind is TokenKind.OpenParen or TokenKind.OpenBracket or TokenKind.OpenBrace;
    static bool Closes(TokenKind kind) => kind is TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.CloseBrace;

    /// <summary>Whether a compound assignment such as <c>+=</c> begins at token <paramref name="i"/>.</summary>
    static bool Compounds(IReadOnlyList<Token> tokens, int i) => tokens[i].Kind is TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent
            or TokenKind.Ampersand or TokenKind.Pipe or TokenKind.Caret or TokenKind.ShiftLeft or TokenKind.ShiftRight
        && i + 1 < tokens.Count && tokens[i + 1] is { Kind: TokenKind.Assign, Trivia: 0 };

    /// <summary>The token that begins at character <paramref name="start"/>, or the last one, which ends the file, if none does.</summary>
    static int TokenAt(IReadOnlyList<Token> tokens, int start) {
        var (low, high) = (0, tokens.Count - 1);
        while (low < high) {
            var middle = (low + high) / 2;
            if (tokens[middle].Start < start) low = middle + 1; else high = middle;
        }
        return tokens[low].Start == start ? low : tokens.Count - 1;
    }

    /// <summary>The message and edits of a mistake that <c>Grammar.parse</c> reports.</summary>
    /// <remarks>
    /// Each case says what the numbers of its message are. A span that is empty stands at the end of the file, where a token is missing.
    /// Whatever the tokens and the span give is worked out here, so that the parser passes on only what it alone knows.
    /// </remarks>
    internal static (Message Problem, Edit[] Fix) Parser(Reported r) {
        var (source, tokens, span) = (r.Source, r.Tokens, r.Span);
        // The token that the message stands at. Only a missing token at the end of the file has an empty span.
        var at = span.Start == span.End ? tokens.Count - 1 : TokenAt(tokens, span.Start);
        string Text(Span s) => source.Slice(s);
        string Found(int i) => tokens[i].Kind == TokenKind.End ? "end of file" : $"`{Text(tokens[i].Span)}`";
        int After(int i) => i == 0 ? 0 : tokens[i - 1].End;
        TokenKind KindAt(int i) => i < tokens.Count ? tokens[i].Kind : TokenKind.End;
        var here = Text(span);

        // A missing token or name: what is expected, and the text that an edit writes after the token before.
        (Message, Edit[]) Missing(string expected, string insert) {
            var tight = insert is ")" or "]" or "," or ":" or ">" or ".";
            var place = After(at);
            // Which operand a missing `)` should follow cannot be told where an operator stands since its `(`.
            var open = insert == ")" ? at - 1 : -1;
            for (var level = 0; open >= 0 && (level > 0 || !Opens(tokens[open].Kind)); open--) {
                level += Closes(tokens[open].Kind) ? 1 : Opens(tokens[open].Kind) ? -1 : 0;
            }
            var unsure = open >= 0 && Enumerable.Range(open, at - open).Any(i => Puck.Compiler.Parser.Precedence(tokens[i].Kind, Text(tokens[i].Span)) > 0);
            return (new($"Expected {(expected.StartsWith('\'') && expected.EndsWith('\'') ? $"`{expected[1..^1]}`" : expected)}, found {Found(at)}"),
                [new Edit(Span.At(place), tight ? insert : " " + insert, unsure || !(tight || insert is "(" or "[" or "{" or "}" or "=" or "->" or ";") ? Trust.Suggestion : Trust.Fix)]);
        }

        // The parts of a compound assignment whose sign is token `sign`, of a statement that begins at character `unit`
        // and whose value ends at character `end`: the place, the operator, the value, and the value as an operand.
        (string Target, string By, string Right, string Grouped, Span Both) Compound(int sign, int unit, int end, bool grouped) {
            var target = Text(new Span(unit, After(sign)));
            var right = Text(new Span(Math.Min(tokens[Math.Min(sign + 2, tokens.Count - 1)].Start, end), end));
            return (target, Text(tokens[sign].Span), right, grouped ? $"({right})" : right, Span.Between(tokens[sign].Span, tokens[sign + 1].Span));
        }

        switch (r.Code, r.What) {
            // A is the kind of the token that is missing.
            case ("S001", 0): return Missing($"'{Spelling((TokenKind)r.A)}'", Spelling((TokenKind)r.A));
            // A is the Expected that is missing.
            case ("S001", 1): {
                var (said, insert, names) = Expected[r.A];
                return Missing(names ? $"a name for {said}" : said, insert);
            }
            // A value where a type stands: A is 0 for a field of state and 1 for a member of a struct. The span is the `=`.
            case ("S001", 2): {
                var colon = at > 0 && tokens[at - 1].Kind == TokenKind.Colon ? 1 : 0;
                var name = Text(tokens[Math.Max(at - 1 - colon, 0)].Span);
                var minus = KindAt(at + 1) == TokenKind.Minus;
                var value = at + (minus ? 2 : 1) is var i && i < tokens.Count ? tokens[i].Value ?? Text(tokens[i].Span) : "";
                var type = KindAt(at + (minus ? 2 : 1)) == TokenKind.Number ? (value.Contains('.') ? "fixed64" : minus ? "i32" : "u32") : value is "true" or "false" ? "bool" : null;
                return (new($"Expected a type for {(r.A == 0 ? "field" : "member")} `{name}`, found `=`") {
                    Help = $"Write the type between the name and the value, as in `{name}: {type ?? "type"} = ...`.",
                }, [new Edit(Span.At(After(at)), (colon > 0 ? " " : ": ") + (type ?? "fixed64"), type is null ? Trust.Placeholder : Trust.Suggestion)]);
            }
            // `++` or `--` where a value stands.
            case ("S001", 3): return (new($"There is no operator `{here}`") { Note = "Changing a variable gives no value." }, []);
            // A compound assignment where a value stands: A is the character where the value began.
            case ("S001", 4): return (new($"`{here}` is a statement and has no value") { Help = $"Assign on its own line, then use `{Text(new Span(r.Chars(r.A), After(at)))}`." }, []);
            // A is the number of the keyword that is missing.
            case ("S001", 5): return Missing($"'{Keywords[r.A]}'", Keywords[r.A]);

            // A token written twice.
            case ("S002", 0): return (new($"Duplicate token {(tokens[at].Kind == TokenKind.End ? "at end of file" : $"`{here}`")}"), [new Edit(span, "")]);
            // One token too many before the kind of token in A, or before the example that the Expected in A gives.
            case ("S002", 1 or 2): {
                var text = r.What == 1 ? Spelling((TokenKind)r.A) : Expected[r.A].Insert;
                return (new($"Unexpected token {(tokens[at].Kind == TokenKind.End ? "at end of file" : $"`{here}`")} before `{text}`"), [new Edit(span, "")]);
            }
            // A token in place of the Expected in A.
            case ("S002", 3): return (new($"Expected {Expected[r.A].Said}, found {Found(at)}"), [new Edit(span, "")]);
            case ("S002", 4): return (new("Unexpected `}` before the next indented line"), [new Edit(span, "")]);
            // The span holds all the values.
            case ("S002", 5):
                return (new("Values separated by commas need parentheses") { Help = "Enclose all of them in one pair of parentheses." },
                    [new Edit(Span.At(span.Start), "(", Trust.Suggestion), new Edit(Span.At(span.End), ")", Trust.Suggestion)]);
            // A compound assignment with an operator that has none: A is the character where the statement begins and B where its value ends.
            // From 6, 1 more where the value is itself an operation and 2 more where the place holds a call, which the long form would run twice.
            case ("S002", >= 6 and <= 9): {
                var (target, by, _, grouped, _) = Compound(at, r.Chars(r.A), r.Chars(r.B), (r.What - 6 & 1) != 0);
                return (new($"Compound assignment `{here}` is not supported") { Help = $"Write `{target} = {target} {by} {grouped}`." },
                    [new Edit(new Span(r.Chars(r.A), r.Chars(r.B)), $"{target} = {target} {by} {grouped}", (r.What - 6 & 2) != 0 ? Trust.Suggestion : Trust.Fix)]);
            }
            // `++` or `--` as a statement: A is the character where the statement begins.
            case ("S002", 10): {
                var by = Text(tokens[at].Span);
                return (new($"There is no operator `{here}`") { Help = $"Write `{Text(new Span(r.Chars(r.A), After(at)))} {by}= 1`." }, [new Edit(new Span(After(at), span.End), $" {by}= 1", Trust.Fix)]);
            }
            case ("S002", 11):
                return (new("`match` is a statement and has no value") { Help = "Declare a `var` before the `match` and assign it in each match arm." }, [new Edit(span, "0", Trust.Placeholder)]);
            // A type on what takes its type from an input: A is 0 for a seat, 1 for a port and 2 for an export.
            case ("S002", 12):
                return (new($"{(r.A == 0 ? "A seat" : r.A == 1 ? "A port" : "An export")} cannot have a type annotation") { Note = "Its type is inferred from the bound input.", Help = "Remove the type annotation." },
                    [new Edit(span, "")]);

            // A is the Expected whose name a keyword cannot be.
            case ("S003", _): return (new($"Keyword `{here}` cannot name {Expected[r.A].Said}"), [new Edit(span, here + "_")]);

            // A misspelt keyword: A is the Expected that stands here and B the number of the keyword that was meant.
            case ("S004", 0): return (new($"Expected {Expected[r.A].Said}, found `{here}`") { Help = $"Did you mean `{Keywords[r.B]}`?" }, [new Edit(span, Keywords[r.B])]);
            case ("S004", 1): return (new($"Declaration `{here}` must appear inside a `module`"), [new Edit(Span.At(span.Start), "module Main\n")]);
            // Text that was skipped: A says where (0 a file, 1 a module, 2 a pass, 3 a world, 4 a node) and B is the character where it ends.
            case ("S004", 2): {
                var items = r.A == 4 ? NodeItems : WorldItems;
                var (expected, words) = r.A switch {
                    0 => ("`module`, `interface`, `world`, or `node`", Tops),
                    1 => ("a module item or top-level declaration", [.. Puck.Compiler.Parser.Items, .. Tops]),
                    2 => ("`vertex`, `fragment`, `kernel` or `draw`", Stages),
                    _ => ($"`{string.Join("`, `", items)}` or an instance", items),
                };
                var near = tokens[at].Kind == TokenKind.Name ? Nearest.To(here, words) : null;
                return (new($"Expected {expected}, found {Found(at)}") { Help = near is null ? null : $"Did you mean `{near}`?" },
                    [near is null ? new Edit(new Span(span.Start, r.Chars(r.B)), "", Trust.Placeholder) : new Edit(span, near)]);
            }
            case ("S004", _): return (new($"Expected a module item, found `{here}`") { Help = "Did you mean `workload`?" }, [new Edit(span, "workload")]);

            case ("S005", _): return (new("`while` loop requires `bound N` (or `unbounded` in node code)"), [new Edit(Span.At(After(at)), " bound 64")]);

            // Nesting too deep: with What 1 an expression had begun, at character A, and the edit puts `0` in its place.
            case ("S006", _): {
                var from = r.What == 0 ? at : TokenAt(tokens, r.Chars(r.A));
                var (end, level) = (from, 0);
                if (tokens[end].Kind != TokenKind.End) {
                    do {
                        level += Opens(tokens[end].Kind) ? 1 : Closes(tokens[end].Kind) ? -1 : 0;
                        end++;
                    } while (tokens[end].Kind != TokenKind.End && (level > 0 || !(Closes(tokens[end].Kind) || tokens[end].Kind == TokenKind.Comma)));
                }
                return (new($"Type, expression or statement nesting exceeds the limit of `{MaxDepth}` levels"), [new Edit(new Span(tokens[from].Start, tokens[Math.Max(end - 1, 0)].End), r.What == 0 ? "" : "0")]);
            }

            case ("S007", _): {
                var word = here.StartsWith('&') ? "and" : "or";
                return (new($"Use `{word}` instead of `{here}`") { Help = $"Replace `{here}` with `{word}`." }, [new Edit(span, $" {word} ", Trust.Fix)]);
            }

            // A second comparison: A and B are the characters where the operand before it begins and ends.
            case ("S008", _):
                return (new("Chained comparisons are not allowed; join separate comparisons with `and`"), [new Edit(Span.At(span.Start), $"and {Text(new Span(r.Chars(r.A), r.Chars(r.B)))} ")]);

            // The span is the operand that needs brackets.
            case ("S010", 0):
                return (new("Parentheses are required to clarify operator precedence") { Help = "Parenthesize the subexpression you intend to evaluate first." },
                    [new Edit(Span.At(span.Start), "(", Trust.Fix), new Edit(Span.At(span.End), ")", Trust.Fix)]);
            // `else` after a compound assignment: A is the character where the statement begins and B where the value after `else` ends.
            // What is 2 where the value before `else` is itself an operation.
            case ("S010", _): {
                var sign = TokenAt(tokens, r.Chars(r.A));
                while (sign < at && !Compounds(tokens, sign)) sign++;
                var (target, by, right, grouped, both) = Compound(sign, r.Chars(r.A), After(at), r.What == 2);
                var other = Text(new Span(Math.Min(tokens[Math.Min(at + 1, tokens.Count - 1)].Start, r.Chars(r.B)), r.Chars(r.B)));
                return (new($"`else` after `{Text(both)}` can be read in two ways") {
                    Help = $"Write `{target} = ({target} {by} {grouped}) else {other}` or `{target} = {target} {by} ({right} else {other})`.",
                }, []);
            }

            // A number that takes no type suffix: the span is the suffix.
            case ("L002", _): return (new($"Type suffix `{here}` is not allowed on this integer") { Help = "Remove the type suffix." }, [new Edit(span, "")]);
        }
        return (new(r.Code), []);
    }
}
