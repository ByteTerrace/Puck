using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// front/examples: the engine's own sources check, and each <c>example</c> and <c>property</c> of them holds in the interpreter and as machine code, as <c>puckc check</c> tells.
/// </summary>
static class ExampleLaws {
    public static void Hold() {
        (string Of, Source[] Sources)[] programs = [
            ("the node, std and src/compiler", MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu", "src/compiler")),
            ("the launcher", [.. Players.StubSources(Paths.Root).Select(f => Files.Read(Paths.Root, f))]),
        ];
        foreach (var (of, sources) in programs) {
            var told = Cases.Check(sources, new Session());
            Assert.True(told.Count == 0, $"{of}:\n{string.Join('\n', told.Take(5))}");
        }
    }
}
