using System.CommandLine;
using Puck.Cli.Format;
using Puck.World.Transpiler.Lsp;

namespace Puck.Cli.Transpiler;

/// <summary><c>puck lsp</c> — launches the Puck Language Server Protocol (LSP) service over stdio.</summary>
public static class LspCommand {
    /// <summary>Builds the configured LSP server used by <c>puck lsp</c>.</summary>
    public static PuckLanguageServer CreateServer() {
        var machines = CliWorldVocabulary.EnsureInstalled();

        return new PuckLanguageServer(
            catalogFingerprint: CliWorldVocabulary.Fingerprint(catalog: machines),
            completeDocument: Puck.GamingBricks.Transpiler.CartridgeLanguageServices.Completions,
            diagnoseDocument: Puck.GamingBricks.Transpiler.CartridgeLanguageServices.Diagnose,
            machines: machines,
            vocabularyResolver: CliVocabularyResolver.Instance
        );
    }

    public static Command Create() {
        var command = new Command(
            description: "Start the Puck Language Server Protocol (LSP) service over standard input/output.",
            name: "lsp"
        );

        command.SetAction(action: async _ => {
            using var stdin = Console.OpenStandardInput();
            using var stdout = Console.OpenStandardOutput();

            await CreateServer().RunAsync(
                input: stdin,
                output: stdout
            ).ConfigureAwait(continueOnCapturedContext: false);
            return 0;
        });

        return command;
    }
}
