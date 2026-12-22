using System.Runtime.CompilerServices;

namespace Puck.Compiler;

/// <summary>What the compiler does when it is loaded, before anything of it is used.</summary>
static class Serving {
    /// <summary>
    /// The search for cycles of calls is written in Puck and belongs to the compiler, and the verifier of PIR, a project below it, asks for it
    /// (<see cref="Pir.Recursion.Search"/>). So it is given before the first function is verified, wherever in the compiler that happens.
    /// </summary>
    [ModuleInitializer]
    internal static void Loaded() => Front.Serve();
}
