sealed partial class Parser {
    private void Worlds() {
        var zone = false;
        var player = false;
        while (Take("world")) {
            var start = Last;
            var name = Identifier("Zone");
            if (B) {
                Tag("world");
            }
            m_names.Clear();
            Expect(C ? "(rate:" : "{ rate");
            Integer("60");
            if (C) {
                Expect("Hz) {");
            }
            var producer = name.Text == "Player" || (task == 6 && name.Text != "Zone" && Here.Text == "seat");
            var expected = producer ? "Player" : "Zone";
            if (name.Text != expected) {
                Error(name, "NAME", $"Expected world '{expected}'.", expected);
            }
            var duplicate = producer ? player || task != 6 : zone;
            var link = Here;
            if (producer || Here.Text == "seat") {
                Expect("seat");
                var seat = Declare("seat");
                Expect(": Stick");
                if (producer) {
                    Expect("export");
                    Declare("export", "intent");
                    Expect(": Stick =");
                    Reference(seat);
                } else {
                    Bind(seat);
                    if (task == 6) {
                        Error(link, "NAME", "Zone needs a sampled link to Player.", Link(true), Last);
                    }
                }
            } else {
                Expect(B ? "import" : "port");
                Declare("port", "visitor");
                Expect(": Stick from");
                Reference("Player");
                Expect(".");
                Reference("intent");
                Bind("visitor");
                if (task != 6) {
                    Error(link, "NAME", "Use a local seat in this edit.", Link(false), Last);
                }
            }
            Budget();
            Expect("}");
            if (duplicate) {
                Error(start, "NAME", $"Remove the extra world '{expected}'.", "", Last);
            }
            player |= producer;
            zone |= !producer;
        }
        if (!zone) {
            Error(Here.Before, "NAME", "Declare Zone.", WorldExample(false));
        }
        if (task == 6 && !player) {
            Error(Here.Before, "NAME", "Declare Player and export its seat.", WorldExample(true));
        }
    }

    private string WorldExample(bool player) {
        var header = player ? "Player" : "Zone";
        var rate = A ? " { rate 60 " : B ? (player ? "#2" : "#1") + " { rate 60 " : "(rate: 60 Hz) { ";
        var budget = A ? "budget { cpu 64 KiB, gpu 1 MiB }" : B ? "budget { cpu 64KiB gpu 1MiB }"
            : "budget { cpu: 64 KiB, gpu: 1 MiB }";
        var body = player ? (B ? "seat pad#1: Stick export intent#1: Stick = pad" : "seat pad: Stick export intent: Stick = pad")
            : Link(task == 6);
        return $"world {header}{rate}{body} {budget} }}";
    }

    private string Link(bool remote) {
        var declaration = remote
            ? (B ? "import visitor#1: Stick from Player.intent" : "port visitor: Stick from Player.intent")
            : (B ? "seat pad#1: Stick" : "seat pad: Stick");
        var sourceName = remote ? "visitor" : "pad";
        var bind = A ? $"Mover(stick = {sourceName})" : B ? $"use Mover as dot#1 bind {sourceName} -> dot.stick"
            : $"use dot = Mover bind dot.stick = {sourceName}";
        return $"{declaration} {bind}";
    }

    private void Bind(string sourceName) {
        if (A) {
            Reference("Mover");
            Expect("(");
            Reference("stick");
            Expect("=");
            Reference(sourceName);
            Expect(")");
        } else if (B) {
            Expect("use");
            Reference("Mover");
            Expect("as");
            var instance = Declare("instance");
            Expect("bind");
            Reference(sourceName);
            Expect("->");
            Reference(instance);
            Expect(".");
            Reference("stick");
        } else {
            Expect("use");
            var instance = Declare("instance");
            Expect("=");
            Reference("Mover");
            Expect("bind");
            Reference(instance);
            Expect(".");
            Reference("stick");
            Expect("=");
            Reference(sourceName);
        }
    }

    private void Budget() {
        Expect(C ? "budget { cpu:" : "budget { cpu");
        Integer("64", B ? "KiB" : "");
        Expect(A ? "KiB, gpu" : B ? "gpu" : "KiB, gpu:");
        Integer("1", B ? "MiB" : "");
        Expect(B ? "}" : "MiB }");
    }
}
