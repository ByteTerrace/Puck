sealed partial class Parser {
    private void Worlds() {
        var zone = false;
        var player = false;
        m_names.Clear();
        while (Take("world")) {
            var name = Declare("world");
            var producer = name == "Player";
            if (producer) {
                player = true;
            } else if (name == "Zone") {
                zone = true;
            } else {
                Error(Last, "NAME", "Expected a world for this task.", task == 6 && !player ? "Player" : "Zone");
            }
            Expect(C ? "(rate:" : "{ rate");
            Integer("60");
            if (C) {
                Expect("Hz) {");
            }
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
                    if (task == 6) {
                        Error(Last.After, "NAME", "Zone needs a sampled link to Player.",
                            B ? " import visitor#1: Stick from Player.intent" : " port visitor: Stick from Player.intent");
                    }
                    Bind(seat);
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
                    Error(Last.After, "NAME", "Use a local seat in this edit.", B ? " seat visitor#1: Stick" : " seat visitor: Stick");
                }
            }
            Budget();
            Expect("}");
        }
        if (!zone) {
            Error(Here.Before, "NAME", "Declare Zone.", WorldExample(false));
        }
        if (task == 6 && !player) {
            Error(Here.Before, "NAME", "Declare Player and export its seat.", WorldExample(true));
        } else if (task != 6 && player) {
            Error(Here.Before, "NAME", "Only Zone belongs in this edit.", WorldExample(false));
        }
    }

    private string WorldExample(bool player) {
        var header = player ? "Player" : "Zone";
        var rate = A ? " { rate 60 " : B ? (player ? "#2" : "#1") + " { rate 60 " : "(rate: 60 Hz) { ";
        var budget = A ? "budget { cpu 64 KiB, gpu 1 MiB }" : B ? "budget { cpu 64KiB gpu 1MiB }"
            : "budget { cpu: 64 KiB, gpu: 1 MiB }";
        var body = player ? (B ? "seat pad#1: Stick export intent#1: Stick = pad" : "seat pad: Stick export intent: Stick = pad")
            : A ? "seat pad: Stick Mover(stick = pad)" : B ? "seat pad#1: Stick use Mover as dot#1 bind pad -> dot.stick"
            : "seat pad: Stick use dot = Mover bind dot.stick = pad";
        return $"world {header}{rate}{body} {budget} }}";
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
