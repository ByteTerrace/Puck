using System.Diagnostics;

namespace Puck.Laws;

public static class WhyLaws {
    static string World(string text) {
        var folder = Scratch.Fresh("why");
        File.WriteAllText(Path.Combine(folder, "case.puck"), text + "\n");
        return folder;
    }

    static string Ask(string folder, string field, int tick, params string[] options) {
        using var process = Process.Start(new ProcessStartInfo("dotnet",
            [typeof(Compiler.Program).Assembly.Location, "why", folder, field, "--tick", tick.ToString(), .. options]) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode, errors.Result);
        return output;
    }

    static void Includes(string output, params string[] expected) {
        foreach (var part in expected) Assert.True(output.Contains(part, StringComparison.Ordinal), $"Missing '{part}' in:\n{output}");
    }

    public static void Loops() {
        var game = World("""
            module Moths
            struct Lamp { on: bool heat: u32 }
            state {
              glow: [Lamp; 2]
              outage: bool = false
              safe: u32 in 0..=256 = 0
            }
            begin { glow[1].heat = 11 }
            tick {
              if outage { for j in 0..2 { glow[j].heat = 0 } }
              glow[0].heat = 12
              safe = 0
              for i in 0..256 {
                let tile: u32 in 0..2 = if i < 68 then 0 else 1
                if glow[tile].heat >= 6 { safe += 1 }
              }
              outage = true
            }
            world shelter {
              rate 30
              Moths()
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """);
        Includes(Ask(game, "Moths.safe", 2), "Moths.safe = 68", "was 256", "iteration 67", "68 writes", "188", "glow[1].heat", "case.puck:10");
        Includes(Ask(game, "Moths.glow[1].heat", 2), "was 11", "iteration 1", "case.puck:10", "outage = true");
        Includes(Ask(game, "Moths.glow[0].heat", 2), "was 0", "case.puck:11");
        Includes(Ask(game, "Moths.glow[1].on", 2), "never written");
    }

    public static void Rebound() {
        var game = World("""
            module Ball
            import Cushions
            state { v: fixed64x2 = (0, 0) }
            tick {
              v = Cushions.bounce(v = (0, from_raw(-2)), normal = (2, 1), restitution = 0)
            }
            world rebound {
              rate 60
              Ball()
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """);
        File.Copy(Path.Combine(Paths.Root, "worlds", "pinball", "cushions.puck"), Path.Combine(game, "cushions.puck"));
        Includes(Ask(game, "Ball.v", 1, "--dice", "1", "--deeper"), "case.puck:5", "raw (0, -1)", "cushions.puck:131",
            "cushions.puck:127", "was false", "cushions.puck:126", "raw (1, -2)");
    }

    public static void Scalar() {
        var game = World("""
            module Door
            state {
              age: u32 = 0
              coins: u32 = 0
              price: u32 = 0
              empty: u32 = 0
            }
            begin { price = 7 }
            fn advance(own: &State) { own.age = sat(own.age + 1) }
            tick {
              advance(own = &state)
              if age == 1 { coins = price }
              if age == 3 { coins = 7 }
            }
            world hall {
              rate 30
              Door()
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """);
        Includes(Ask(game, "Door.coins", 2, "--dice", "1"), "Door.coins = 7", "tick 1", "case.puck:12", "age == 1", "case.puck:8", "price = 7");
        Includes(Ask(game, "Door.coins", 4, "--dice", "1"), "last written at tick 3", "case.puck:13", "was 7");
        Includes(Ask(game, "Door.empty", 2, "--dice", "1"), "never written");
    }
}
