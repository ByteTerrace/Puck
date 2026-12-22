using System.Runtime.CompilerServices;

namespace Puck.Compiler;

/// <summary>What the compiler does when it is loaded, before anything of it is used.</summary>
static class Serving {
    /// <summary>
    /// The search for cycles of calls and the writer of layouts are written in Puck and belong to the compiler, and projects below it ask for them: the verifier
    /// of PIR (<see cref="Pir.Recursion.Search"/>) and the formats (<see cref="Formats.LayoutDescriptor.Writer"/>). So they are given before anything of the compiler runs.
    /// </summary>
    [ModuleInitializer]
    internal static void Loaded() => Front.Serve();
}
