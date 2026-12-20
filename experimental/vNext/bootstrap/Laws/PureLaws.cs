using Puck.Compiler;
using Puck.Compiler.X64;

namespace Puck.Laws;

/// <summary>
/// Emission reads a function and never changes it: every function of the node is emitted twice, with the function described before and after
/// (the owner, 12-20: "emission and judging never change their input"). A change of the function or other bytes the second time fails.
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
        Assert.True(count > 100, $"only {count} functions were emitted, so the law judged too little");
        Console.WriteLine($"x86/pure: {count} functions emitted twice, each unchanged and alike");
    }
}
