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
