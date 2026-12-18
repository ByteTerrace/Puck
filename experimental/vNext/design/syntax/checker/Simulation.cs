sealed partial class Parser {
    private readonly Dictionary<string, bool> m_state = []; // true for Q16.16
    private readonly HashSet<string> m_previous = [];
    private readonly HashSet<string> m_inputs = [];
    private string m_self = "s";
    private string m_output = "v";
    private string Field(string name) => C ? m_self + "." + name : name;

    private void Constant() {
        Expect("const");
        Declare("constant", "step");
        if (!B) {
            Expect(": " + Wide);
        }
        Expect("=");
        Number(Unit, true);
    }

    private void State() {
        if (!B) {
            Expect(A ? "state {" : "state State {");
        }
        while (B ? Take("state") : Here.Text != "}") {
            var name = Declare("state");
            Expect(":");
            var small = Here.Text == (C ? "q16" : Small);
            var type = Here;
            Expect(small ? Small : Wide);
            var needsSmall = name == "travel" && task >= 4;
            if (small != needsSmall && (name == "travel" || name == X || name == "y")) {
                Error(type, "TYPE", $"Check the width of {name} in this edit.", needsSmall ? Small : Wide, Last);
            }
            m_state[name] = small;
            var unit = B && small ? "fx32" : Unit;
            if (Take("=")) {
                Number(unit, true);
            } else {
                Error(Last.After, "DEFAULT", $"Give {name} a default.", " = 0" + unit);
            }
            if (A && Take("from")) {
                Identifier();
            }
            if (C && !Take(",")) {
                break;
            }
        }

        foreach (var field in task < 3 ? new[] { X, "y" } : [X, "y", "travel"]) {
            if (m_state.ContainsKey(field)) {
                continue;
            }
            var small = field == "travel" && task >= 4;
            var id = m_tags.TryGetValue("state", out var tags) ? Enumerable.Range(1, tags.Count + 1).First(i => !tags.Contains(i)) : 1;
            var declaration = A ? field : B ? $"state {field}#{id}" : $"@id({id}) {field}";
            var comma = C && m_state.Count != 0 && Last.Text != "," ? ", " : "";
            var literal = B && small ? "0fx32" : "0" + Unit;
            Error(Here.Before, "NAME", $"Missing state '{field}'.",
                $"{comma}{declaration}: {(small ? Small : Wide)} = {literal} ");
        }
        if (!B) {
            Expect("}");
        }
    }

    private void Tick() {
        Expect("tick");
        AccessSet? previous = null, read = null, write = null;
        if (B) {
            Declare("tick");
            previous = Access("prev");
            read = Access("read");
            write = Access("write");
        } else if (C) {
            Declare("tick");
            Expect("(mut");
            m_self = Declare("state parameter");
            Expect(": State, in");
            Declare("input", "stick");
            Expect(": Stick, out");
            m_output = Declare("output");
            Expect(": View) @phase(integrate) @budget(ops:");
            Integer("128");
            Expect(")");
        }
        Expect("{");
        var written = new HashSet<string>();
        while (Here.Text != "}" && !(C && Here.Text == m_output)) {
            Assignment(false, written);
        }
        if (C) {
            // The only out value is a final projection of fixed state into the snapshot.
            Reference(m_output);
            Expect("= View {");
            Reference(m_viewField);
            Expect(": vec2(");
            Coordinate();
            Expect(",");
            Coordinate();
            Expect(") }");
        }
        Expect("}");
        previous?.Check(this, m_previous, m_state.Keys);
        read?.Check(this, m_inputs, ["stick"]);
        write?.Check(this, written, m_state.Keys);
    }

    private void Migration() {
        if (task != 4) {
            var start = Here;
            while (Here.Text is not ("" or "}" or "pass" or "view" or "render_pass")) {
                ++m_index;
            }
            Take("}");
            Error(start, "COVER", "This edit has no migration from its predecessor.", "", Last);
            return;
        }
        var header = A ? "migrate {" : B ? "migrate from previous(old: Old) -> New {"
            : "migrate from previous(old: State) -> State {";
        string Copy(string field) => field + " = " + (m_state[field] ? $"narrow(old.{field})" : $"old.{field}");
        var separator = C ? ", " : " ";
        if (Here.Text != "migrate") {
            Error(Here.Before, "COVER", "Narrowing requires a migration.",
                header + " " + string.Join(separator, m_state.Keys.Select(Copy)) + " } ");
            return;
        }
        Expect(header);
        var assigned = new HashSet<string>();
        while (Here.Text != "}") {
            Assignment(true, assigned);
            if (C && !Take(",")) {
                break;
            }
        }
        foreach (var field in m_state.Keys.Except(assigned)) {
            var prefix = C && assigned.Count > 0 && Last.Text != "," ? ", " : " ";
            Error(Here.Before, "COVER", $"Migration must initialize '{field}'.", prefix + Copy(field) + " ");
        }
        Expect("}");
    }

    private void Assignment(bool migrating, HashSet<string> written) {
        var start = Identifier();
        var name = start.Text;
        if (Take(".")) {
            name += "." + Identifier().Text;
        }
        var field = C && !migrating && name.StartsWith(m_self + ".", StringComparison.Ordinal)
            ? name[(m_self.Length + 1)..] : name;
        var valid = m_state.TryGetValue(field, out var small) && name == (migrating ? field : Field(field));
        if (!valid) {
            var target = m_state.Keys.Except(written).FirstOrDefault() ?? X;
            Error(start, "WRITE", "Assign only a state field.", migrating ? target : Field(target), Last);
        }
        Expect("=");
        var rhs = Here;
        var result = Expression(migrating);
        if (valid && result != small) {
            var conversion = small ? "narrow" : "wide";
            Wrap(rhs, Last, conversion, $"Use {conversion} for '{field}'.");
        }
        if (valid && !written.Add(field) && (migrating || B)) {
            var end = C && Here.Text == "," ? Here : Last;
            Error(start, migrating ? "COVER" : "WRITE", $"Assign {field} only once.", "", end);
        }
    }

    private void Wrap(Token first, Token last, string function, string message) {
        var contents = string.Join(" ", m_tokens.SkipWhile(t => t != first).TakeWhile(t => t != last)
            .Append(last).Select(t => t.Text));
        Error(first, "TYPE", message, $"{function}({contents})", last);
    }

    // Multiplication binds tighter than addition. The only fact propagated is narrow vs wide.
    private bool Expression(bool migrating, int minimum = 1, int depth = 0) {
        if (depth > 128) {
            Error(Here, "SYNTAX", "Simplify the nested expression.", "0" + Unit);
            throw new SyntaxFailure();
        }
        var start = Here;
        var small = Atom(migrating, depth);
        while (true) {
            if (Here.Text == "as" && m_tokens[m_index + 1].Text is "f32" or "f16") {
                var cast = Here;
                m_index += 2;
                Error(cast, "FLOAT", "Remove the floating conversion from simulation.", "", Last);
            }
            var precedence = Here.Text switch { "*" => 2, "+" or "-" => 1, _ => 0 };
            if (precedence < minimum) {
                return small;
            }
            if (small) {
                Wrap(start, Last, "wide", "Widen before arithmetic.");
            }
            ++m_index;
            var right = Here;
            if (Expression(migrating, precedence + 1, depth + 1)) {
                Wrap(right, Last, "wide", "Widen before arithmetic.");
            }
            small = false;
        }
    }

    private bool Atom(bool migrating, int depth) {
        bool Nested() => Expression(migrating, 1, depth + 1);
        if (Take("-")) {
            return Expression(migrating, 3, depth + 1);
        }
        if (Take("(")) {
            var small = Nested();
            Expect(")");
            return small;
        }
        if (Here.IsNumber) {
            var small = B && Here.Text.EndsWith("fx32", StringComparison.Ordinal);
            Number(small ? "fx32" : Unit, true);
            return small;
        }
        if (Here.Text is "f32" or "float" or "float2" or "shown" or "f32x2" or "f32x4") {
            Error(Here, "FLOAT", "Remove the floating conversion from simulation.", "");
            ++m_index;
            Expect("(");
            var value = Nested();
            Expect(")");
            return value;
        }
        if (Take("clamp")) {
            Expect("(");
            Nested();
            Expect(",");
            Nested();
            Expect(",");
            Nested();
            Expect(")");
            return false;
        }
        if (Here.Text is "wide" or "narrow") {
            var narrow = Take("narrow");
            if (!narrow) {
                Expect("wide");
            }
            Expect("(");
            Nested();
            Expect(")");
            return narrow;
        }
        if (Take("step")) {
            return false;
        }
        if (!migrating && Here.Text == (A ? "stick" : B ? "axis" : "q48")) {
            if (B) {
                Expect("axis(");
                Reference("stick");
                Expect(")");
            } else {
                if (C) {
                    Expect("q48::from_q15(");
                }
                Reference("stick");
            }
            Expect(".");
            if (!Take("x") && !Take("y")) {
                Reference("x");
            }
            if (C) {
                Expect(")");
            }
            m_inputs.Add("stick");
            return false;
        }
        if (migrating || !A) {
            Reference(migrating ? "old" : B ? "prev" : m_self);
            Expect(".");
        }
        var field = StateName();
        if (migrating) {
            return false; // The T3 layout is entirely wide.
        }
        m_previous.Add(field);
        return m_state.GetValueOrDefault(field);
    }

    private string StateName() {
        var token = Identifier(X);
        if (!m_state.ContainsKey(token.Text)) {
            Error(token, "NAME", $"Unknown state '{token.Text}'.", X);
        }
        return token.Text;
    }
}
