using System.CommandLine;
using System.Text;

using Puck.Cli.Creation;
using Puck.Cli.Mesh;
using Puck.Cli.Reach;
using Puck.Cli.Shaders;
using Puck.Cli.Test;
using Puck.Cli.Transpiler;
using Puck.Cli.Vocabulary;

namespace Puck.Cli;

/// <summary>
/// The world-authoring verbs this assembly holds, and the startup the process that runs them needs. The <c>puck</c>
/// root composes <see cref="Verbs"/> beside every other verb.
/// </summary>
public static class WorldsRoot {
    /// <summary>Creates this assembly's verbs.</summary>
    /// <returns>compile, creation, decompile, disclosure, embed, eval, library, lint, lsp, mesh, migrate, reach, symbol and
    /// test.</returns>
    public static IEnumerable<Command> Verbs() => [
        CompileCommand.Create(),
        CreationCommand.Create(),
        DecompileCommand.Create(),
        TestCommand.CreateDisclosure(),
        EmbedCommand.Create(),
        Puck.Cli.Library.LibraryCommand.Create(),
        LintCommand.Create(),
        LspCommand.Create(),
        MeshCommand.Create(),
        EvalCommand.Create(),
        PuckMigrateCommand.Create(),
        ReachCommand.Create(),
        SymbolCommand.Create(),
        TestCommand.Create(),
        PlayerDerivedProducts.Create(),
    ];
    /// <summary>Creates the <c>puck shaders</c> subverbs this assembly holds: the ones that compose a world document or
    /// open a device, which the shader tool assembly does not reference.</summary>
    /// <returns>specialize and statistics.</returns>
    public static IEnumerable<Command> ShaderVerbs() => [SpecializeCommand.Create(), StatisticsCommand.Create()];
    /// <summary>This assembly's generated products, which <c>puck generate</c> holds.</summary>
    /// <returns>library, verbs and vocabulary.</returns>
    public static IEnumerable<CliGeneratedProduct> Products() => [Puck.Cli.Library.LibraryCommand.Product, VerbsCommand.Product, VocabularyCommand.Product];
    /// <summary>Prepares the process before any verb runs.</summary>
    public static void Start() {
        // Every verb emits source text — matched lines, comment records, drift reports — so the streams carry
        // whatever the tree contains. Without this the host falls back to the machine's console code page and
        // quietly substitutes non-ASCII (an em dash becomes '-', a math symbol becomes '?'), which corrupts the
        // JSONL data streams and makes output machine-dependent. The setter suppresses the byte-order mark.
        Console.OutputEncoding = Encoding.UTF8;
        // A world source the CLI compiles for a document (a basis or an import `puck test` stages, a composition a verb
        // reads) is compiled once across processes, sharing the game's persisted compile cache. The per-user directory is
        // named at this entry point, as the game names it at its own.
        Puck.World.Transpiler.WorldCompileSession.Shared.Persist(directory: Puck.Abstractions.PuckUserDirectory.Resolve(name: "compilations"));
    }
}
