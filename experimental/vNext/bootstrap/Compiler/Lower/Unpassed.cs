using Puck.Pir;

namespace Puck.Compiler;

public sealed partial class Lowering {
    /// <summary>The PIR of <paramref name="module"/> as its bodies give it, before any pass: what the checker written in Puck has to give too.</summary>
    internal static Module Unpassed(ModuleSymbol module) => new Lowering(module).Module();
}
