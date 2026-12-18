using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

using Puck.Abstractions;

namespace Puck.Cli.Agents;

/// <summary>The launch of one turn of an agent run: a first turn when <see cref="Session"/> is <see langword="null"/>,
/// otherwise a continuation of that session.</summary>
/// <param name="Worktree">The directory the agent works in, its working directory and workspace root.</param>
/// <param name="MainCheckout">The checkout that owns the run store, independent of the agent's workspace.</param>
/// <param name="Session">The CLI's own session id to continue, or <see langword="null"/> for a new session.</param>
/// <param name="Model">The model to ask for, or <see langword="null"/> for the CLI's configured default.</param>
/// <param name="Effort">The reasoning effort to ask for, or <see langword="null"/> for the CLI's configured default.</param>
/// <param name="Extra">Further arguments passed to the CLI as given, after the ones this launch spells.</param>
public sealed record AgentTurnLaunch(string Worktree, string MainCheckout, string? Session, string? Model, string? Effort, IReadOnlyList<string> Extra);
/// <summary>One model a CLI reports it can run.</summary>
/// <param name="Slug">The name the CLI's model option takes.</param>
/// <param name="Name">The CLI's display name, or <see langword="null"/> when it reports none.</param>
/// <param name="Efforts">The reasoning efforts the model takes, as the CLI spells them; empty when the CLI does not say.</param>
/// <param name="DefaultEffort">The effort the model runs at when none is asked for, or <see langword="null"/>.</param>
public sealed record AgentModel(string Slug, string? Name, IReadOnlyList<string> Efforts, string? DefaultEffort);
/// <summary>The tokens a run used, by the CLI's own count, in the classes a provider prices apart. A class the CLI's stream
/// does not report is <see langword="null"/>, never a guessed 0, and so is every class of a run that reported no usage.</summary>
/// <param name="FreshInput">The input tokens neither read from nor written to the prompt cache.</param>
/// <param name="CacheWrites">The input tokens written to the prompt cache.</param>
/// <param name="CacheReads">The input tokens read from the prompt cache.</param>
/// <param name="Output">The output tokens, reasoning included.</param>
public readonly record struct AgentTokens(long? FreshInput, long? CacheWrites, long? CacheReads, long? Output) {
    /// <summary>Sums two counts class by class. A class is <see langword="null"/> only where neither count knows it, so a
    /// sum covers what was reported.</summary>
    /// <param name="left">One count.</param>
    /// <param name="right">The other.</param>
    /// <returns>The sum.</returns>
    public static AgentTokens operator +(AgentTokens left, AgentTokens right) => new(
        CacheReads: Add(left: left.CacheReads, right: right.CacheReads),
        CacheWrites: Add(left: left.CacheWrites, right: right.CacheWrites),
        FreshInput: Add(left: left.FreshInput, right: right.FreshInput),
        Output: Add(left: left.Output, right: right.Output)
    );

    private static long? Add(long? left, long? right) => ((left is { } known) ? (known + (right ?? 0)) : right);
}
/// <summary>What one turn's event stream says so far: a fold of its events, which a later event extends.</summary>
/// <param name="Session">The CLI's session id, once the stream has named it.</param>
/// <param name="Finished">Whether the stream holds the CLI's own end-of-turn event.</param>
/// <param name="Succeeded">Whether that event reports success; <see langword="false"/> while unfinished.</param>
/// <param name="Message">The agent's last message: its whole answer once finished.</param>
/// <param name="Error">The failure the stream reports, or <see langword="null"/>.</param>
/// <param name="Usage">The token usage the CLI reports, as the CLI shapes it, or <see langword="null"/>.</param>
/// <param name="Events">How many events the stream holds.</param>
/// <param name="Activity">A short description of the latest step (a command run, a file written, a message), or
/// <see langword="null"/>.</param>
/// <param name="Model">The model the CLI says the turn ran on, where its stream says (Claude Code's and Antigravity's
/// start events do; Codex's do not); <see langword="null"/> otherwise.</param>
/// <param name="Exhausted">What the provider said when it refused the turn for its account, where the stream says so in an
/// event of its own (a rejected rate limit, an HTTP 429); <see langword="null"/> otherwise.</param>
public sealed record AgentTurnReading(bool Finished, bool Succeeded, int Events, string? Session = null, string? Message = null, string? Error = null,
    JsonElement? Usage = null, string? Activity = null, string? Model = null, string? Exhausted = null) {
    /// <summary>The reading of a stream with no events.</summary>
    public static readonly AgentTurnReading Empty = new(Activity: null, Error: null, Events: 0, Finished: false, Message: null, Session: null, Succeeded: false, Usage: null);

    /// <summary>Gets what the provider said when it refused an unsuccessful turn for its account: the stream's own refusal
    /// event, or failing that the refusal its failure names; <see langword="null"/> for a turn that succeeded or that the
    /// provider did not refuse.</summary>
    [JsonIgnore]
    public string? Refusal => (Succeeded ? null : (Exhausted ?? AgentCli.ExhaustionIn(text: Error)));
}
/// <summary>Reads and writes an <see cref="AgentCli"/> as its <see cref="AgentCli.Name"/>, refusing a name no CLI answers to.</summary>
public sealed class AgentCliJsonConverter : JsonConverter<AgentCli> {
    /// <inheritdoc/>
    public override AgentCli Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        if (reader.TokenType != JsonTokenType.String) {
            throw new JsonException(message: $"expected a CLI name string, not {reader.TokenType}.");
        }
        var name = reader.GetString();

        return (((name is not null) && (AgentCli.Named(name: name) is { } cli))
            ? cli
            : throw new JsonException(message: $"names no CLI: {name}."));
    }
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, AgentCli value, JsonSerializerOptions options) => writer.WriteStringValue(value: value.Name);
}
/// <summary>
/// One coding-agent CLI <c>puck agents</c> drives: how a turn is launched and continued without a terminal, how the
/// prompt reaches it (always on standard input, so a long brief meets no command-line limit), how its machine-readable
/// event stream folds into one <see cref="AgentTurnReading"/> a line at a time, and how it counts tokens. It also names
/// how the CLI reports its version, sign-in and models. Nothing here chooses a model, an effort or a permission mode: an
/// unset one is the CLI's own configured default.
/// </summary>
[JsonConverter(typeof(AgentCliJsonConverter))]
public abstract partial class AgentCli {
    /// <summary>Claude Code (<c>claude</c>).</summary>
    public static readonly AgentCli Claude = new ClaudeCli();
    /// <summary>OpenAI Codex (<c>codex</c>).</summary>
    public static readonly AgentCli Codex = new CodexCli();
    /// <summary>Google Antigravity (<c>agy</c>).</summary>
    public static readonly AgentCli Antigravity = new AntigravityCli();
    /// <summary>Every CLI, in name order.</summary>
    public static IReadOnlyList<AgentCli> All { get; } = [Antigravity, Claude, Codex];
    /// <summary>Every CLI's name, in name order, as a refusal lists them.</summary>
    public static string Names { get; } = string.Join(separator: ", ", values: All.Select(selector: static cli => cli.Name));

    /// <summary>Gets the name <c>puck agents</c> calls the CLI by, which is also its executable's name.</summary>
    public abstract string Name { get; }
    /// <summary>Gets the product the CLI is.</summary>
    public abstract string Product { get; }
    /// <summary>Gets the other names the CLI is accepted by.</summary>
    public abstract IReadOnlyList<string> Aliases { get; }
    /// <summary>Gets what an agent running in this CLI needs to know about its environment to take over work, as the
    /// baton of a relay tells it; <see langword="null"/> when nothing.</summary>
    public abstract string BatonHint { get; }
    /// <summary>Gets the arguments that report whether the CLI is signed in.</summary>
    public abstract IReadOnlyList<string> SignInArguments { get; }
    /// <summary>Gets the arguments that list the CLI's models, or <see langword="null"/> when it has no such report.</summary>
    public virtual IReadOnlyList<string>? ModelArguments => null;

    /// <summary>Gets whether each turn's usage is the session's running total (so the latest turn's is the run's) rather
    /// than the turn's own.</summary>
    protected abstract bool UsageIsCumulative { get; }

    /// <summary>Finds a CLI by its name or one of its aliases, ignoring case.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The CLI, or <see langword="null"/> for a name no CLI answers to.</returns>
    public static AgentCli? Named(string name) => All.FirstOrDefault(predicate: cli =>
        (string.Equals(a: cli.Name, b: name, comparisonType: StringComparison.OrdinalIgnoreCase) ||
         cli.Aliases.Contains(value: name, comparer: StringComparer.OrdinalIgnoreCase)));
    /// <summary>The arguments that run one turn.</summary>
    /// <param name="launch">The turn.</param>
    /// <returns>The arguments, the CLI's executable not included.</returns>
    public abstract IReadOnlyList<string> TurnArguments(AgentTurnLaunch launch);
    /// <summary>What the turn's standard input carries for <paramref name="prompt"/>.</summary>
    /// <param name="prompt">The prompt.</param>
    /// <returns>The input.</returns>
    public abstract string TurnInput(string prompt);
    /// <summary>Whether a sign-in report says the CLI is signed in.</summary>
    /// <param name="result">The report's process result.</param>
    /// <returns>Whether it is signed in.</returns>
    public virtual bool SignedIn(ChildProcessResult result) => (result.ExitCode == 0);
    /// <summary>Reads a model listing.</summary>
    /// <param name="stdout">What <see cref="ModelArguments"/> printed.</param>
    /// <returns>The models, in the order listed.</returns>
    public virtual IReadOnlyList<AgentModel> Models(string stdout) => [];
    /// <summary>Resolves a model family to the newest model of it that <paramref name="catalog"/> lists: the slugs that hold
    /// every dash-separated word of <paramref name="family"/> among their own, and the highest version among them.</summary>
    /// <param name="family">The family, such as <c>astra</c> or <c>orchestrator-neon</c>.</param>
    /// <param name="effort">The effort to ask for, or <see langword="null"/>.</param>
    /// <param name="catalog">What the CLI lists.</param>
    /// <returns>The model, or <see langword="null"/> when none is of the family, and the effort to pass with it.</returns>
    public virtual (string? Model, string? Effort) ResolveFamily(string family, string? effort, IReadOnlyList<AgentModel> catalog) =>
        (Newest(catalog: catalog, family: family, keep: null)?.Slug, effort);
    /// <summary>Reads a turn's event stream from its start, one JSON event a line.</summary>
    /// <param name="lines">The stream's lines.</param>
    /// <returns>What the stream says.</returns>
    public AgentTurnReading Read(IEnumerable<string> lines) => lines.Aggregate(func: Fold, seed: AgentTurnReading.Empty);
    /// <summary>Extends a reading by one line of the stream. A line that is not a JSON object is no event and changes
    /// nothing.</summary>
    /// <param name="reading">The reading so far.</param>
    /// <param name="line">The line, without its end.</param>
    /// <returns>The reading with the line.</returns>
    public AgentTurnReading Fold(AgentTurnReading reading, string line) =>
        (line.StartsWith(value: '{') ? Fold(line: Encoding.UTF8.GetBytes(s: line), reading: reading) : reading);
    /// <summary>Extends a reading by one line of the stream, as UTF-8. A line that is not a JSON object is no event and
    /// changes nothing.</summary>
    /// <param name="reading">The reading so far.</param>
    /// <param name="line">The line, without its end.</param>
    /// <returns>The reading with the line.</returns>
    public AgentTurnReading Fold(AgentTurnReading reading, ReadOnlySpan<byte> line) {
        if (line.IsEmpty || (line[0] != ((byte)'{'))) { return reading; }
        try {
            var reader = new Utf8JsonReader(jsonData: line);

            using var document = JsonDocument.ParseValue(reader: ref reader);

            // A value followed by anything but whitespace is no event.
            if (reader.BytesConsumed != line.TrimEnd(trimElements: " \t\r"u8).Length) { return reading; }
            return Fold(element: document.RootElement, reading: (reading with { Events = (reading.Events + 1) }));
        } catch (JsonException) {
            return reading;
        }
    }

    /// <summary>Extends a run's token count by one turn's usage report: a turn's own report adds to the count, a session's
    /// running total replaces it, and a turn without one leaves it.</summary>
    /// <param name="previous">The count through the turn before.</param>
    /// <param name="usage">The turn's usage report, as the CLI shapes it, or <see langword="null"/>.</param>
    /// <returns>The count through the turn.</returns>
    internal AgentTokens CountTokens(AgentTokens previous, JsonElement? usage) => ((usage is not { ValueKind: JsonValueKind.Object } report)
        ? previous
        : (UsageIsCumulative ? Tokens(usage: report) : (previous + Tokens(usage: report))));

    /// <summary>Reads one usage report into its classes. Every CLI's <c>output_tokens</c> already includes its reasoning.</summary>
    /// <param name="usage">The report, a JSON object.</param>
    /// <returns>The classes, <see langword="null"/> where the report does not give one.</returns>
    protected abstract AgentTokens Tokens(JsonElement usage);
    /// <summary>Folds one event into a reading.</summary>
    /// <param name="reading">The reading so far, the event counted.</param>
    /// <param name="element">The event, a JSON object.</param>
    /// <returns>The reading with the event.</returns>
    protected abstract AgentTurnReading Fold(AgentTurnReading reading, JsonElement element);
    /// <summary>The newest model of a family in a catalog, among those <paramref name="keep"/> admits (all when
    /// <see langword="null"/>); the first listed wins a tie.</summary>
    protected static AgentModel? Newest(IReadOnlyList<AgentModel> catalog, string family, Func<string[], bool>? keep) => catalog
        .Select(selector: static (model, index) => (Model: model, Index: index, Words: model.Slug.Split(separator: '-')))
        .Where(predicate: entry => (family.Split(separator: '-').All(predicate: word => entry.Words.Contains(
            value: word,
            comparer: StringComparer.OrdinalIgnoreCase
        )) && ((keep is null) || keep(arg: entry.Words))))
        .OrderByDescending(keySelector: static entry => Version(words: entry.Words))
        .ThenBy(keySelector: static entry => entry.Index)
        .Select(selector: static entry => entry.Model)
        .FirstOrDefault();

    // The version a slug carries in its numeric words, such as 6.3 in gpt-6.3-astra or 4 in gemini-4-neon-xhigh.
    private static Version Version(string[] words) {
        foreach (var word in words) {
            if ((word.Length > 0) && char.IsAsciiDigit(c: word[0]) && System.Version.TryParse(input: (word.Contains(value: '.') ? word : $"{word}.0"), result: out var version)) { return version; }
        }
        return new Version(major: 0, minor: 0);
    }

    /// <summary>The refusal a failure's text names, clipped, or <see langword="null"/> when it names none. Only ever applied to
    /// what a CLI reports as a failure or an error, never to what the agent says, which may well discuss rate limits.</summary>
    /// <param name="text">The failure's text.</param>
    /// <returns>The refusal, or <see langword="null"/>.</returns>
    public static string? ExhaustionIn(string? text) => (((text is not null) && Refusal().IsMatch(input: text)) ? Clip(length: 240, text: text) : null);

    // The words a provider uses when it refuses a turn for its account rather than for anything the agent did.
    [GeneratedRegex(
        options: RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        pattern: @"usage[ _-]limit|rate[ _-]?limit|(?<!disk )quota|resource[ _]exhausted|\b429\b|at capacity|no capacity|credit balance|insufficient credits|out of credits"
    )]
    private static partial Regex Refusal();

    /// <summary>Clips <paramref name="text"/> to one line of at most <paramref name="length"/> characters.</summary>
    /// <param name="text">The text.</param>
    /// <param name="length">The most characters, the ellipsis included.</param>
    /// <returns>The line, or <see langword="null"/> for no text.</returns>
    public static string? Clip(string? text, int length = 160) {
        if (text is null) { return null; }
        var line = text.ReplaceLineEndings(replacementText: " ").Trim();

        return ((line.Length <= length) ? line : (line[..(length - 1)] + "…"));
    }

    /// <summary>Reads a member of an object, or an undefined element when <paramref name="node"/> is no object or lacks it.</summary>
    protected static JsonElement Member(JsonElement node, string member) =>
        (((node.ValueKind == JsonValueKind.Object) && node.TryGetProperty(propertyName: member, value: out var value)) ? value : default);
    /// <summary>Reads a string member, or <see langword="null"/> when it is absent or not a string.</summary>
    protected static string? Text(JsonElement node, string member) =>
        ((Member(member: member, node: node) is { ValueKind: JsonValueKind.String } value) ? value.GetString() : null);
    /// <summary>Reads an id member, or <see langword="null"/> when it is absent, not a string or empty: a CLI that fails
    /// before it opens a session reports the session's id as an empty string, which names nothing to continue.</summary>
    protected static string? Id(JsonElement node, string member) =>
        (((Text(member: member, node: node) is { } id) && !string.IsNullOrWhiteSpace(value: id)) ? id : null);
    /// <summary>Reads a token count member, or <see langword="null"/> when it is absent or not a whole number.</summary>
    protected static long? Count(JsonElement node, string member) =>
        (((Member(member: member, node: node) is { ValueKind: JsonValueKind.Number } count) && count.TryGetInt64(value: out var tokens)) ? tokens : null);
    /// <summary>Reads a Boolean member, or <see langword="null"/> when it is absent or not a Boolean.</summary>
    protected static bool? Flag(JsonElement node, string member) => Member(member: member, node: node).ValueKind switch {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };
    /// <summary>A member's JSON as written, clipped to one line, or <see langword="null"/> when it is absent.</summary>
    protected static string? Json(JsonElement node, string member, int length) =>
        ((Member(member: member, node: node) is { ValueKind: not JsonValueKind.Undefined } value) ? Clip(length: length, text: value.GetRawText()) : null);
    /// <summary>A usage report kept beyond the event it came in, or <see langword="null"/> when the event has none.</summary>
    protected static JsonElement? Usage(JsonElement node) =>
        ((Member(member: "usage", node: node) is { ValueKind: JsonValueKind.Object } usage) ? usage.Clone() : null);
    /// <summary>The arguments asking for a model and an effort the way most CLIs spell them.</summary>
    protected static IEnumerable<string> ModelAndEffort(AgentTurnLaunch launch, string modelOption = "--model", string effortOption = "--effort") {
        if (launch.Model is { Length: > 0 } model) { yield return modelOption; yield return model; }
        if (launch.Effort is { Length: > 0 } effort) { yield return effortOption; yield return effort; }
    }
}
