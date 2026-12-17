using System.Text.Json;
using System.Text.Json.Nodes;

using Puck.Abstractions;

namespace Puck.Cli.Agents;

/// <summary>One CLI's default in a repository's <c>.agents/puck-agents.json</c>: a model family and an effort.</summary>
/// <param name="Family">The model family, such as <c>astra</c>, <c>neon</c> or <c>opus</c>, resolved to the family's newest
/// model when a run starts.</param>
/// <param name="Effort">The reasoning effort, or <see langword="null"/> for the model's own.</param>
public sealed record AgentDefault(string? Family, string? Effort);

/// <summary>
/// The model and effort a run asks for when it names neither: the repository's own choice, kept in
/// <c>.agents/puck-agents.json</c> beside the other files every agent CLI reads from <c>.agents</c>, as a model family and
/// an effort per CLI. A family resolves when the run starts to the newest model of it that the CLI lists, so a new
/// release is used without anyone editing the file; a run that names its model or effort keeps it. A repository with no
/// such file, or no entry for a CLI, leaves the CLI's own configured default.
/// </summary>
public static class AgentDefaults {
    /// <summary>The file, under a checkout's top level.</summary>
    public static readonly string FileUnderCheckout = Path.Combine(path1: ".agents", path2: "puck-agents.json");
    private static readonly TimeSpan CatalogTimeout = TimeSpan.FromSeconds(seconds: 60);

    /// <summary>Reads the default for <paramref name="cli"/> from the checkout holding <paramref name="worktree"/>.</summary>
    /// <param name="worktree">A directory in the checkout.</param>
    /// <param name="cli">The CLI.</param>
    /// <returns>The default, or <see langword="null"/> when the checkout names none for it.</returns>
    public static AgentDefault? Read(string worktree, AgentCli cli) {
        for (var directory = new DirectoryInfo(path: worktree); directory is not null; directory = directory.Parent) {
            var file = Path.Combine(path1: directory.FullName, path2: FileUnderCheckout);

            if (File.Exists(path: file)) {
                try {
                    var entry = JsonNode.Parse(json: File.ReadAllText(path: file))?["defaults"]?[cli.Name];

                    return ((entry is JsonObject) ? new AgentDefault(Effort: (string?)entry["effort"], Family: (string?)entry["family"]) : null);
                } catch (Exception exception) when (exception is JsonException or IOException or InvalidOperationException or FormatException) {
                    return null;
                }
            }
            // A checkout's top level holds .git (a directory, or a file in a linked worktree): the file is not above it.
            if (Directory.Exists(path: Path.Combine(path1: directory.FullName, path2: ".git")) || File.Exists(path: Path.Combine(path1: directory.FullName, path2: ".git"))) { break; }
        }
        return null;
    }
    /// <summary>Resolves what a run asks for: <paramref name="model"/> and <paramref name="effort"/> as given, and each one left
    /// unset from the checkout's default for <paramref name="cli"/>, its family resolved against the CLI's own model list.</summary>
    /// <param name="cli">The CLI.</param>
    /// <param name="worktree">The run's worktree.</param>
    /// <param name="model">The model asked for, or <see langword="null"/>.</param>
    /// <param name="effort">The effort asked for, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the model list.</param>
    /// <returns>The model and effort to ask for, whether a default supplied either, or why the default could not resolve.</returns>
    public static async Task<(string? Model, string? Effort, bool Defaulted, string? Refusal)> ResolveAsync(AgentCli cli, string worktree, string? model, string? effort, CancellationToken cancellationToken = default) {
        if (((model is not null) && (effort is not null)) || (Read(cli: cli, worktree: worktree) is not { } fallback)) { return (model, effort, false, null); }
        if ((model is not null) || (fallback.Family is null)) { return (model, (effort ?? fallback.Effort), ((effort is null) && (fallback.Effort is not null)), null); }
        IReadOnlyList<AgentModel> catalog = [];

        if (cli.ModelArguments is { } listing) {
            try {
                var result = await ChildProcess.RunAsync(arguments: listing, cancellationToken: cancellationToken, fileName: ChildProcess.FindExecutable(name: cli.Name), timeout: CatalogTimeout, workingDirectory: worktree).ConfigureAwait(continueOnCapturedContext: false);

                if ((result.ExitCode == 0) && !result.TimedOut) { catalog = cli.Models(stdout: result.Stdout); }
            } catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { }
        }
        var resolved = cli.ResolveFamily(catalog: catalog, effort: (effort ?? fallback.Effort), family: fallback.Family);

        return ((resolved.Model is null)
            ? (null, null, false, $"the repository's default for {cli.Name} ({FileUnderCheckout}) names the model family {fallback.Family}, and {cli.Name} lists no model of it; name the model with --model.")
            : (resolved.Model, resolved.Effort, true, null));
    }
}
