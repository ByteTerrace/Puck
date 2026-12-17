using System.ComponentModel;
using System.Text.Json;

using Puck.Abstractions;

namespace Puck.Cli.Agents;

/// <summary>One CLI's default in a repository's <c>.agents/puck-agents.json</c>: a model family and an effort.</summary>
/// <param name="Family">The model family, such as <c>astra</c>, <c>neon</c> or <c>opus</c>, resolved to the family's newest
/// model when a run starts.</param>
/// <param name="Effort">The reasoning effort, or <see langword="null"/> for the model's own.</param>
public sealed record AgentDefault(string? Family, string? Effort);

/// <summary>What a run asks its CLI for once the repository's defaults have filled what it left unset.</summary>
/// <param name="Model">The model, or <see langword="null"/> for the CLI's own default.</param>
/// <param name="Effort">The effort, or <see langword="null"/> for the CLI's own default.</param>
/// <param name="Defaulted">Whether a repository default supplied either.</param>
/// <param name="Refusal">Why the defaults could not be resolved, or <see langword="null"/>.</param>
public sealed record AgentAsk(string? Model, string? Effort, bool Defaulted, string? Refusal = null);

/// <summary>
/// The model and effort a run asks for when it names neither: the repository's own choice, kept in
/// <c>.agents/puck-agents.json</c> beside the other files every agent CLI reads from <c>.agents</c>, as a model family and
/// an effort per CLI. A family resolves when the run starts to the newest model of it that the CLI lists, so a new release
/// is used without anyone editing the file; a run that names its model or effort keeps it. A checkout with no such file, or
/// no entry for a CLI, leaves the CLI's own configured default. A file that cannot be read refuses the run rather than
/// passing for no file.
/// </summary>
public static class AgentDefaults {
    /// <summary>The file, under a checkout's top level.</summary>
    public static readonly string FileUnderCheckout = Path.Combine(path1: ".agents", path2: "puck-agents.json");
    private static readonly TimeSpan CatalogTimeout = TimeSpan.FromSeconds(seconds: 60);

    /// <summary>Reads the default for <paramref name="cli"/> from the checkout holding <paramref name="worktree"/>.</summary>
    /// <param name="worktree">A directory in the checkout.</param>
    /// <param name="cli">The CLI.</param>
    /// <returns>The default, or <see langword="null"/> when the checkout names none for it.</returns>
    /// <exception cref="InvalidDataException">The checkout's file is not the defaults' JSON, or cannot be read.</exception>
    public static AgentDefault? Read(string worktree, AgentCli cli) {
        if (Find(worktree: worktree) is not { } file) { return null; }
        try {
            using var document = JsonDocument.Parse(utf8Json: File.ReadAllBytes(path: file));
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object) {
                throw new InvalidOperationException(message: $"its root is {root.ValueKind}, not an object");
            }
            if (!root.TryGetProperty(propertyName: "defaults", value: out var defaults) || (defaults.ValueKind == JsonValueKind.Null)) { return null; }
            if (defaults.ValueKind != JsonValueKind.Object) {
                throw new InvalidOperationException(message: $"its defaults is {defaults.ValueKind}, not an object");
            }
            if (!defaults.TryGetProperty(propertyName: cli.Name, value: out var entry) || (entry.ValueKind == JsonValueKind.Null)) { return null; }
            if (entry.ValueKind != JsonValueKind.Object) {
                throw new InvalidOperationException(message: $"its {cli.Name} entry is {entry.ValueKind}, not an object");
            }
            return new AgentDefault(Effort: Text(entry: entry, member: "effort"), Family: Text(entry: entry, member: "family"));
        } catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) {
            throw new InvalidDataException(innerException: exception, message: $"the repository's defaults ({file}) cannot be read: {exception.Message}");
        }

        // A member that is present must be a string.
        static string? Text(JsonElement entry, string member) => (entry.TryGetProperty(propertyName: member, value: out var value) ? value.ValueKind switch {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null => null,
            _ => throw new InvalidOperationException(message: $"its {member} is {value.ValueKind}, not a string"),
        } : null);
    }
    /// <summary>Resolves what a run asks for: <paramref name="model"/> and <paramref name="effort"/> as given, and each one left
    /// unset from the checkout's default for <paramref name="cli"/>, its family resolved against the CLI's own model list.</summary>
    /// <param name="cli">The CLI.</param>
    /// <param name="worktree">The run's worktree.</param>
    /// <param name="model">The model asked for, or <see langword="null"/>.</param>
    /// <param name="effort">The effort asked for, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the model list.</param>
    /// <returns>What to ask for, or why the default could not resolve.</returns>
    public static async Task<AgentAsk> ResolveAsync(AgentCli cli, string worktree, string? model, string? effort, CancellationToken cancellationToken = default) {
        if ((model is not null) && (effort is not null)) { return new AgentAsk(Defaulted: false, Effort: effort, Model: model); }
        AgentDefault? fallback;

        try {
            fallback = Read(cli: cli, worktree: worktree);
        } catch (InvalidDataException exception) {
            return new AgentAsk(Defaulted: false, Effort: null, Model: null, Refusal: $"{exception.Message}; fix it, or name the model and effort.");
        }
        if (fallback is null) { return new AgentAsk(Defaulted: false, Effort: effort, Model: model); }
        if ((model is not null) || (fallback.Family is not { } family)) {
            return new AgentAsk(Defaulted: ((effort is null) && (fallback.Effort is not null)), Effort: (effort ?? fallback.Effort), Model: model);
        }
        var (catalog, unlisted) = await CatalogAsync(cancellationToken: cancellationToken, cli: cli, worktree: worktree).ConfigureAwait(continueOnCapturedContext: false);
        var (resolved, resolvedEffort) = cli.ResolveFamily(catalog: catalog, effort: (effort ?? fallback.Effort), family: family);

        if (resolved is not null) { return new AgentAsk(Defaulted: true, Effort: resolvedEffort, Model: resolved); }
        return new AgentAsk(Defaulted: false, Effort: null, Model: null, Refusal: ((unlisted is null)
            ? $"the repository's default for {cli.Name} ({FileUnderCheckout}) names the model family {family}, and {cli.Name} lists no model of it; name the model with --model."
            : $"the repository's default for {cli.Name} ({FileUnderCheckout}) names the model family {family}, and {cli.Name} could not list its models ({unlisted}); name the model with --model."));
    }

    // The defaults file of the checkout holding a directory: a checkout's top level holds .git (a directory, or a file in a
    // linked worktree), and the file is never read from above it.
    private static string? Find(string worktree) {
        for (var directory = new DirectoryInfo(path: worktree); directory is not null; directory = directory.Parent) {
            var file = Path.Combine(path1: directory.FullName, path2: FileUnderCheckout);

            if (File.Exists(path: file)) { return file; }
            if (Path.Exists(path: Path.Combine(path1: directory.FullName, path2: ".git"))) { return null; }
        }
        return null;
    }
    // What the CLI lists, or why it could not; a CLI with no listing lists nothing.
    private static async Task<(IReadOnlyList<AgentModel> Catalog, string? Failure)> CatalogAsync(AgentCli cli, string worktree, CancellationToken cancellationToken) {
        if (cli.ModelArguments is not { } listing) { return ([], null); }
        try {
            var result = await ChildProcess.RunAsync(
                arguments: listing,
                cancellationToken: cancellationToken,
                fileName: ChildProcess.FindExecutable(name: cli.Name),
                timeout: CatalogTimeout,
                workingDirectory: worktree
            ).ConfigureAwait(continueOnCapturedContext: false);

            return (result.TimedOut ? ([], $"{string.Join(separator: ' ', values: listing)} timed out")
                : ((result.ExitCode != 0) ? ([], $"{string.Join(separator: ' ', values: listing)} exited {result.ExitCode}") : (cli.Models(stdout: result.Stdout), null)));
        } catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or IOException) {
            return ([], exception.Message);
        }
    }
}
