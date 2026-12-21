using Puck.Compiler;
using Puck.Compiler.X64;

namespace Puck.Laws;

/// <summary>
/// Checks that emission never mutates its input function by emitting every node function twice and asserting
/// the input descriptor and output bytes remain identical.
/// </summary>
static class PureLaws {
    public static void Emission() {
        var before = Emitter.EmittedTwice;
        Emitter.Twice.Value = true;
        try {
            var c = new Session().Compile(MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu"), true);
            Assert.True(c.All.Count == 0, string.Join('\n', c.All));
        } finally {
            Emitter.Twice.Value = false;
        }
        var count = Emitter.EmittedTwice - before;
        Assert.True(count > 100, $"only {count} functions emitted; too few to verify");
        Console.WriteLine($"x86/pure: {count} functions emitted twice with identical inputs and bytes");
    }
}
