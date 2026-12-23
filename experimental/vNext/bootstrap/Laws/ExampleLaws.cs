using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// front/examples: the node, std and <c>src/compiler</c> check, and each <c>example</c> and <c>property</c> of them holds in the interpreter and as machine code, as <c>puckc check</c> tells.
/// </summary>
static class ExampleLaws {
    public static void Hold() {
        // The node and the compiler are separate programs. Each declares its own Plans and Snapshots.
        var told = Cases.Check(MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu"), new Session());
        told.AddRange(Cases.Check(MappedModules.Sources("src/compiler", "src/std"), new Session()));
        Assert.True(told.Count == 0, string.Join('\n', told.Take(5)));
    }
}
