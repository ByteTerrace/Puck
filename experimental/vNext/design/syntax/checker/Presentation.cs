sealed partial class Parser {
    private string m_viewField = "at";
    private string m_view = "point";

    // Form B declares upper bounds. The actual accesses must fit inside them.
    private sealed record AccessSet(Token Kind, Token End, List<string> Names) {
        public void Check(Parser parser, IEnumerable<string> used, IEnumerable<string> allowed) {
            var missing = used.Except(Names).ToArray();
            var unknown = Names.Except(allowed).ToArray();
            if (missing.Length == 0 && unknown.Length == 0 && Names.Count == Names.Distinct().Count()) {
                return;
            }
            var replacement = Names.Intersect(allowed).Union(missing);
            parser.Error(Kind, "ACCESS", $"Check the {Kind.Text} set for missing, invalid or repeated names.",
                $"{Kind.Text}({string.Join(", ", replacement)})", End);
        }
    }

    private AccessSet Access(string kind) {
        var start = Here;
        Expect(kind + "(");
        var names = new List<string>();
        if (!Take(")")) {
            do {
                names.Add(Identifier().Text);
            } while (Take(","));
            Expect(")");
        }
        return new(start, Last, names);
    }

    private void ViewType() {
        Expect("view View {");
        m_viewField = Identifier("at").Text;
        Expect(": vec2<q48<m>> }");
    }

    private string Coordinate() {
        if (A) {
            Expect("shown(");
        } else if (C) {
            Reference(m_self);
            Expect(".");
        }
        var name = StateName();
        if (A) {
            Expect(")");
        }
        return name;
    }

    private void View() {
        Expect("view");
        m_view = Declare("view");
        var read = Access("read");
        Expect("= float2(");
        var first = Coordinate();
        Expect(",");
        var second = Coordinate();
        Expect(")");
        read.Check(this, [first, second], m_state.Keys);
    }

    private void Color() {
        Expect(C ? "vec4(" : "(");
        for (var i = 0; i < 4; ++i) {
            if (i > 0) {
                Expect(",");
            }
            Number(B ? "f" : "", false);
        }
        Expect(")");
    }

    private void Pass() {
        Expect(C ? "render_pass" : "pass");
        Declare("pass");
        if (A) {
            Expect(": graphics(screen, clear =");
            Color();
            Expect(") {");
        } else if (B) {
            Expect("raster(vertices=3, samples=1)");
            var read = Access("read");
            read.Check(this, [m_view], [m_view]);
            Expect("write(surface.clear");
            Color();
            Expect(") {");
        } else {
            Expect("(in");
            m_view = Identifier("v").Text;
            Expect(": View, out");
            var attachment = Identifier("col");
            if (attachment.Text == m_view) {
                Error(attachment, "NAME", "Use separate input and output parameters.", m_view + "Color");
            }
            Expect(": ColorAttachment<RGBA8>) @place(gpu) @budget(ops:");
            Integer("256");
            Expect(") {");
        }

        Expect("push {");
        var center = Declare("push");
        Expect(C ? ": vec2<f32> =" : ": f32x2 =");
        if (A) {
            Expect("(");
            Coordinate();
            Expect(",");
            Coordinate();
            Expect(")");
        } else if (B) {
            Reference(m_view);
        } else {
            Expect("float2(");
            Reference(m_view);
            Expect(".");
            Reference(m_viewField);
            Expect(")");
        }
        Expect(",");
        var ink = Declare("push");
        Expect(C ? ": vec4<f32> =" : ": f32x4 =");
        Color();
        Expect("}");

        Expect("vertex(");
        var index = Identifier("i").Text;
        Expect(A ? ": vertex_index) -> position { (" : B ? ") { return clip("
            : ": u32) -> vec4<f32> { return vec4(");
        var centerFirst = Take(center);
        if (centerFirst) {
            Expect("+");
        }
        Expect("corner(");
        Reference(index);
        Expect(")");
        if (!centerFirst) {
            Expect("+");
            Reference(center);
        }
        Expect(",");
        Number(B ? "f" : "", false);
        Expect(",");
        Number(B ? "f" : "", false);
        Expect(") }");

        Expect(A ? "fragment -> color0 {" : B ? "fragment() =" : "fragment() -> vec4<f32> { return");
        Reference(ink);
        Expect(A ? "} draw 3 }" : B ? "} }" : "} } }");
    }
}
