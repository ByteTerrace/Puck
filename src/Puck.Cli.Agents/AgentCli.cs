using System.Text.Json;
using System.Text.Json.Nodes;

using Puck.Abstractions;

namespace Puck.Cli.Agents;

/// <summary>The launch of one turn of an agent run: a first turn when <see cref="Session"/> is <see langword="null"/>,
/// otherwise a continuation of that session.</summary>
/// <param name="Worktree">The directory the agent works in, its working directory and workspace root.</param>
/// <param name="Session">The CLI's own session id to continue, or <see langword="null"/> for a new session.</param>
/// <param name="Model">The model to ask for, or <see langword="null"/> for the CLI's configured default.</param>
/// <param name="Effort">The reasoning effort to ask for, or <see langword="null"/> for the CLI's configured default.</param>
/// <param name="Extra">Further arguments passed to the CLI as given, after the ones this launch spells.</param>
public sealed record AgentTurnLaunch(string Worktree, string? Session, string? Model, string? Effort, IReadOnlyList<string> Extra);

/// <summary>One model a CLI reports it can run.</summary>
/// <param name="Slug">The name the CLI's model option takes.</param>
/// <param name="Name">The CLI's display name, or <see langword="null"/> when it reports none.</param>
/// <param name="Efforts">The reasoning efforts the model takes, as the CLI spells them; empty when the CLI does not say.</param>
/// <param name="DefaultEffort">The effort the model runs at when none is asked for, or <see langword="null"/>.</param>
public sealed record AgentModel(string Slug, string? Name, IReadOnlyList<string> Efforts, string? DefaultEffort);

/// <summary>What one turn's event stream says so far.</summary>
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
/// <param name="Exhausted">What the provider said when it refused the turn for its account (a usage, rate or quota limit,
/// or no capacity), read from the CLI's own failure events after the fact; <see langword="null"/> when it did not.</param>
public sealed record AgentTurnReading(string? Session, bool Finished, bool Succeeded, string? Message, string? Error, JsonNode? Usage, int Events, string? Activity, string? Model = null, string? Exhausted = null);

/// <summary>
/// One coding-agent CLI <c>puck agents</c> drives: how a turn is launched and continued without a terminal, how the
/// prompt reaches it (always on standard input, so a long brief meets no command-line limit), and how its machine-readable
/// event stream is read back into one <see cref="AgentTurnReading"/>. It also names how the CLI reports its version,
/// sign-in and models. Nothing here chooses a model, an effort or a permission mode: an unset one is the CLI's own
/// configured default.
/// </summary>
public abstract class AgentCli {
    /// <summary>Claude Code (<c>claude</c>).</summary>
    public static readonly AgentCli Claude = new ClaudeCli();
    /// <summary>OpenAI Codex (<c>codex</c>).</summary>
    public static readonly AgentCli Codex = new CodexCli();
    /// <summary>Google Antigravity (<c>agy</c>).</summary>
    public static readonly AgentCli Antigravity = new AntigravityCli();
    /// <summary>Every CLI, in name order.</summary>
    public static IReadOnlyList<AgentCli> All { get; } = [Antigravity, Claude, Codex];

    /// <summary>Gets the name <c>puck agents</c> calls the CLI by, which is also its executable's name.</summary>
    public abstract string Name { get; }
    /// <summary>Gets the product the CLI is.</summary>
    public abstract string Product { get; }
    /// <summary>Gets the other names the CLI is accepted by.</summary>
    public abstract IReadOnlyList<string> Aliases { get; }
    /// <summary>Gets what an agent running in this CLI needs to know about its environment to take over work, as the
    /// baton of a relay tells it; <see langword="null"/> when nothing.</summary>
    public virtual string? BatonHint => null;
    /// <summary>Gets the arguments that report whether the CLI is signed in.</summary>
    public abstract IReadOnlyList<string> SignInArguments { get; }
    /// <summary>Gets the arguments that list the CLI's models, or <see langword="null"/> when it has no such report.</summary>
    public virtual IReadOnlyList<string>? ModelArguments => null;

    /// <summary>Finds a CLI by its name or one of its aliases, ignoring case.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The CLI, or <see langword="null"/> for a name no CLI answers to.</returns>
    public static AgentCli? Named(string name) => All.FirstOrDefault(predicate: cli => (string.Equals(a: cli.Name, b: name, comparisonType: StringComparison.OrdinalIgnoreCase) || cli.Aliases.Any(predicate: alias => string.Equals(a: alias, b: name, comparisonType: StringComparison.OrdinalIgnoreCase))));
    /// <summary>The arguments that run one turn.</summary>
    /// <param name="launch">The turn.</param>
    /// <returns>The arguments, the CLI's executable not included.</returns>
    public abstract IReadOnlyList<string> TurnArguments(AgentTurnLaunch launch);
    /// <summary>What the turn's standard input carries for <paramref name="prompt"/>; the input is closed after it.</summary>
    /// <param name="prompt">The prompt.</param>
    /// <returns>The input.</returns>
    public virtual string TurnInput(string prompt) => prompt;
    /// <summary>Reads a turn's event stream, one JSON event a line; a line that is not a JSON object is skipped.</summary>
    /// <param name="lines">The stream's lines so far.</param>
    /// <returns>What the stream says.</returns>
    public AgentTurnReading Read(IEnumerable<string> lines) {
        var state = new ReadState();

        foreach (var line in lines) {
            if (line.Length == 0 || line[0] != '{') { continue; }
            JsonObject? element;

            try { element = JsonNode.Parse(json: line) as JsonObject; } catch (JsonException) { continue; }
            if (element is null) { continue; }
            state.Events++;
            Read(element: element, state: state);
        }
        return new AgentTurnReading(Activity: state.Activity, Error: state.Error, Events: state.Events, Finished: state.Finished, Exhausted: (state.Exhausted ?? (((state.Finished && state.Succeeded) || (state.Error is null)) ? null : ExhaustionIn(text: state.Error))), Message: state.Message, Model: state.Model, Session: state.Session, Succeeded: (state.Finished && state.Succeeded), Usage: state.Usage);
    }
    /// <summary>Whether a sign-in report says the CLI is signed in.</summary>
    /// <param name="result">The report's process result.</param>
    /// <returns>Whether it is signed in.</returns>
    public virtual bool SignedIn(ChildProcessResult result) => (result.ExitCode == 0);
    /// <summary>Resolves a model family to the newest model of it that <paramref name="catalog"/> lists: the slugs that hold
    /// every dash-separated word of <paramref name="family"/> among their own, and the highest version among them.</summary>
    /// <param name="family">The family, such as <c>astra</c> or <c>orchestrator-neon</c>.</param>
    /// <param name="effort">The effort to ask for, or <see langword="null"/>.</param>
    /// <param name="catalog">What the CLI lists.</param>
    /// <returns>The model, or <see langword="null"/> when none is of the family, and the effort to pass with it.</returns>
    public virtual (string? Model, string? Effort) ResolveFamily(string family, string? effort, IReadOnlyList<AgentModel> catalog) => (Newest(catalog: catalog, family: family, keep: null)?.Slug, effort);
    /// <summary>The newest model of a family in a catalog, among those <paramref name="keep"/> admits (all when
    /// <see langword="null"/>); the first listed wins a tie.</summary>
    protected static AgentModel? Newest(IReadOnlyList<AgentModel> catalog, string family, Func<string[], bool>? keep) => catalog
        .Select(selector: static (model, index) => (Model: model, Index: index, Words: model.Slug.Split(separator: '-')))
        .Where(predicate: entry => family.Split(separator: '-').All(predicate: word => entry.Words.Contains(value: word, comparer: StringComparer.OrdinalIgnoreCase)) && ((keep is null) || keep(arg: entry.Words)))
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
    /// <summary>Reads a model listing.</summary>
    /// <param name="stdout">What <see cref="ModelArguments"/> printed.</param>
    /// <returns>The models, in the order listed.</returns>
    public virtual IReadOnlyList<AgentModel> Models(string stdout) => [];

    /// <summary>The state one stream read accumulates.</summary>
    protected sealed class ReadState {
        public string? Activity;
        public string? Error;
        public int Events;
        public bool Finished;
        public string? Message;
        public string? Exhausted;
        public string? Model;
        public string? Session;
        public bool Succeeded;
        public JsonNode? Usage;
    }

    /// <summary>Folds one event into <paramref name="state"/>.</summary>
    /// <param name="element">The event.</param>
    /// <param name="state">The read so far.</param>
    protected abstract void Read(JsonObject element, ReadState state);
    /// <summary>The words a provider uses when it refuses a turn for its account rather than for anything the agent did.</summary>
    private static readonly System.Text.RegularExpressions.Regex Refusal = new(options: (System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant), pattern: @"usage limit|rate[ _-]?limit|quota|resource[ _]exhausted|\b429\b|at capacity|credit balance|insufficient credits|out of credits|limit reached|limit exceeded");
    /// <summary>The refusal a failure's text names, clipped, or <see langword="null"/> when it names none. Only ever applied to
    /// what a CLI reports as a failure or an error, never to what the agent says, which may well discuss rate limits.</summary>
    public static string? ExhaustionIn(string? text) => (((text is not null) && Refusal.IsMatch(input: text)) ? Clip(text: text, length: 240) : null);
    /// <summary>Reads a string member, or <see langword="null"/> when it is absent or not a string.</summary>
    protected static string? Text(JsonNode? node, string member) => ((node is JsonObject element) && element.TryGetPropertyValue(propertyName: member, jsonNode: out var value) && (value is JsonValue scalar) && scalar.TryGetValue(value: out string? text)) ? text : null;
    /// <summary>Reads an id member, or <see langword="null"/> when it is absent, not a string or empty: a CLI that fails
    /// before it opens a session reports the session's id as an empty string, which names nothing to continue.</summary>
    protected static string? Id(JsonNode? node, string member) => ((Text(node: node, member: member) is { } id) && !string.IsNullOrWhiteSpace(value: id)) ? id : null;
    /// <summary>Reads a Boolean member, or <see langword="null"/> when it is absent or not a Boolean.</summary>
    protected static bool? Flag(JsonNode? node, string member) => ((node is JsonObject element) && element.TryGetPropertyValue(propertyName: member, jsonNode: out var value) && (value is JsonValue scalar) && scalar.TryGetValue(value: out bool flag)) ? flag : null;
    /// <summary>Clips <paramref name="text"/> to one line of at most <paramref name="length"/> characters.</summary>
    protected static string? Clip(string? text, int length = 160) {
        if (text is null) { return null; }
        var line = text.ReplaceLineEndings(replacementText: " ").Trim();

        return ((line.Length <= length) ? line : (line[..(length - 1)] + "…"));
    }
    /// <summary>The arguments asking for a model and an effort the way most CLIs spell them.</summary>
    protected static IEnumerable<string> ModelAndEffort(AgentTurnLaunch launch, string modelOption = "--model", string effortOption = "--effort") {
        if (launch.Model is { Length: > 0 } model) { yield return modelOption; yield return model; }
        if (launch.Effort is { Length: > 0 } effort) { yield return effortOption; yield return effort; }
    }

    // Claude Code in print mode: the prompt on standard input as text, the stream as stream-json (which needs --verbose).
    // Nobody answers a permission prompt, so one is denied rather than left waiting; the permission mode is the user's.
    private sealed class ClaudeCli : AgentCli {
        public override string Name => "claude";
        public override string Product => "Claude Code";
        public override IReadOnlyList<string> Aliases { get; } = ["claude-code"];
        public override IReadOnlyList<string> SignInArguments { get; } = ["auth", "status"];

        // Claude Code lists no models: its model option takes a family's alias (opus, sonnet, haiku, fable), which it
        // resolves itself to that family's newest model.
        public override (string? Model, string? Effort) ResolveFamily(string family, string? effort, IReadOnlyList<AgentModel> catalog) => (family, effort);

        public override IReadOnlyList<string> TurnArguments(AgentTurnLaunch launch) => [
            "--print", "--output-format", "stream-json", "--verbose", "--input-format", "text", "--permission-prompts", "none",
            .. ((launch.Session is { } session) ? (string[])["--resume", session] : []),
            .. ModelAndEffort(launch: launch),
            .. launch.Extra,
        ];
        public override bool SignedIn(ChildProcessResult result) {
            if (result.ExitCode != 0) { return false; }
            try { return Flag(node: JsonNode.Parse(json: result.Stdout), member: "loggedIn") ?? false; } catch (JsonException) { return false; }
        }
        protected override void Read(JsonObject element, ReadState state) {
            state.Session ??= Id(node: element, member: "session_id");
            switch (Text(node: element, member: "type")) {
                case "system" when (Text(node: element, member: "subtype") == "init"): state.Model ??= Text(node: element, member: "model"); break;
                case "rate_limit_event" when (Text(node: element["rate_limit_info"], member: "status") is { } limit) && (limit != "allowed") && (limit != "allowed_warning"):
                    state.Exhausted ??= $"rate limit {limit} ({Text(node: element["rate_limit_info"], member: "rateLimitType") ?? "unknown window"})";
                    break;
                case "assistant":
                    if (element["message"]?["content"] is JsonArray content) {
                        foreach (var block in content) {
                            switch (Text(node: block, member: "type")) {
                                case "text": state.Message = Text(node: block, member: "text"); state.Activity = Clip(text: state.Message); break;
                                case "tool_use": state.Activity = $"{Text(node: block, member: "name")} {Clip(text: block?["input"]?.ToJsonString(), length: 120)}"; break;
                            }
                        }
                    }
                    break;
                case "result":
                    state.Finished = true;
                    state.Succeeded = (Flag(node: element, member: "is_error") is false) && (Text(node: element, member: "subtype") == "success");
                    state.Message = (Text(node: element, member: "result") ?? state.Message);
                    state.Usage = element["usage"]?.DeepClone();
                    // A failed turn can still say "success" as its subtype (an API error is reported as is_error with
                    // subtype success), so the error is named by the subtype only when that is an error's, and otherwise
                    // by why the turn ended.
                    if (!state.Succeeded) {
                        var kind = ((Text(node: element, member: "subtype") is { } subtype && (subtype != "success")) ? subtype : (Text(node: element, member: "terminal_reason") ?? "error"));

                        state.Error = $"{kind}: {Clip(text: Text(node: element, member: "result"), length: 400)}";
                        // A 429 from the API is the provider refusing the account, whatever the text says.
                        if ((element["api_error_status"] is JsonValue status) && (status.ToString() == "429")) { state.Exhausted ??= $"HTTP 429: {Clip(text: Text(node: element, member: "result"), length: 200)}"; }
                    }
                    break;
            }
        }
    }

    // Codex exec: the prompt on standard input (`-`), the stream as --json JSONL. A resumed session keeps the working
    // directory and sandbox it was started with.
    private sealed class CodexCli : AgentCli {
        public override string Name => "codex";
        public override string Product => "Codex";
        public override IReadOnlyList<string> Aliases { get; } = ["openai-codex"];
        public override string BatonHint => "You run in Codex's sandbox. It ends whatever a command leaves running when the command returns, and it may refuse writes outside this worktree until they are approved. To start, wait on or relay another agent, use the Operator's puck_agent_* tools, which run outside the sandbox, or puck agents with --wait.";
        public override IReadOnlyList<string> SignInArguments { get; } = ["login", "status"];
        public override IReadOnlyList<string>? ModelArguments { get; } = ["debug", "models"];

        public override IReadOnlyList<string> TurnArguments(AgentTurnLaunch launch) => [
            "exec",
            .. ((launch.Session is { } session) ? (string[])["resume", session] : ["--cd", launch.Worktree]),
            "--json",
            .. ((launch.Model is { Length: > 0 } model) ? (string[])["--model", model] : []),
            .. ((launch.Effort is { Length: > 0 } effort) ? (string[])["--config", $"model_reasoning_effort=\"{effort}\""] : []),
            .. launch.Extra,
            "-",
        ];
        public override IReadOnlyList<AgentModel> Models(string stdout) {
            JsonNode? catalog;

            try { catalog = JsonNode.Parse(json: stdout); } catch (JsonException) { return []; }
            var listed = ((catalog is JsonObject root) ? (root["models"] ?? root["data"]) : catalog) as JsonArray;

            return [.. (listed ?? []).OfType<JsonObject>()
                .Where(predicate: static model => (Text(node: model, member: "visibility") is null or "list"))
                .Select(selector: static model => new AgentModel(
                    DefaultEffort: Text(node: model, member: "default_reasoning_level"),
                    Efforts: [.. ((model["supported_reasoning_levels"] as JsonArray) ?? []).Select(selector: static level => ((level is JsonObject entry) ? Text(node: entry, member: "effort") : level?.GetValue<string>())).OfType<string>()],
                    Name: Text(node: model, member: "display_name"),
                    Slug: (Text(node: model, member: "slug") ?? string.Empty)
                ))
                .Where(predicate: static model => (model.Slug.Length > 0))];
        }
        protected override void Read(JsonObject element, ReadState state) {
            switch (Text(node: element, member: "type")) {
                case "thread.started": state.Session ??= Id(node: element, member: "thread_id"); break;
                case "item.started":
                case "item.completed":
                    var item = element["item"];

                    switch (Text(node: item, member: "type")) {
                        case "agent_message": state.Message = Text(node: item, member: "text"); state.Activity = Clip(text: state.Message); break;
                        case "command_execution": state.Activity = $"{Clip(text: Text(node: item, member: "command"), length: 120)} ({Text(node: item, member: "status")})"; break;
                        case "file_change": state.Activity = "file change"; break;
                        case "mcp_tool_call": state.Activity = $"{Text(node: item, member: "server")}/{Text(node: item, member: "tool")} ({Text(node: item, member: "status")})"; break;
                        case "error" when (Text(node: item, member: "severity") != "warning"): state.Error = Clip(text: Text(node: item, member: "message"), length: 400); break;
                    }
                    break;
                case "turn.completed": state.Finished = true; state.Succeeded = true; state.Error = null; state.Usage = element["usage"]?.DeepClone(); break;
                case "turn.failed": state.Finished = true; state.Succeeded = false; state.Error = Clip(text: (Text(node: element["error"], member: "message") ?? element["error"]?.ToJsonString()), length: 400); break;
                case "error": state.Error = Clip(text: Text(node: element, member: "message"), length: 400); break;
            }
        }
    }

    // Antigravity: the prompt as one stream-json user event on standard input (closing the input ends the session after
    // the turn), the stream as stream-json; a continuation names the conversation.
    private sealed class AntigravityCli : AgentCli {
        public override string Name => "agy";
        public override string Product => "Antigravity";
        public override IReadOnlyList<string> Aliases { get; } = ["antigravity"];
        public override string BatonHint => "You run in Antigravity. Run git, builds, tests and puck commands with BypassSandbox: true, since its terminal sandbox refuses writes outside this worktree; and run them in the foreground, since a command left in the background can end your turn before it finishes.";
        public override IReadOnlyList<string> SignInArguments { get; } = ["login", "--status"];
        public override IReadOnlyList<string>? ModelArguments { get; } = ["models"];

        // Antigravity's slugs carry their effort (gemini-4-neon-xhigh): the newest of the family at the effort asked for,
        // which then needs no effort option; failing that, the family's newest with the effort passed beside it.
        public override (string? Model, string? Effort) ResolveFamily(string family, string? effort, IReadOnlyList<AgentModel> catalog) {
            if ((effort is not null) && (Newest(catalog: catalog, family: family, keep: words => string.Equals(a: words[^1], b: effort, comparisonType: StringComparison.OrdinalIgnoreCase)) is { } exact)) { return (exact.Slug, null); }
            return (Newest(catalog: catalog, family: family, keep: null)?.Slug, effort);
        }

        public override IReadOnlyList<string> TurnArguments(AgentTurnLaunch launch) => [
            "--input-format", "stream-json", "--output-format", "stream-json",
            .. ((launch.Session is { } session) ? (string[])["--conversation", session] : []),
            .. ModelAndEffort(launch: launch),
            .. launch.Extra,
        ];
        public override string TurnInput(string prompt) => (new JsonObject { ["event"] = "user", ["message"] = new JsonObject { ["content"] = prompt } }.ToJsonString() + "\n");
        public override IReadOnlyList<AgentModel> Models(string stdout) => [.. stdout.Split(separator: '\n')
            .Select(selector: static line => line.TrimEnd(trimChar: '\r').Split(separator: '\t'))
            .Where(predicate: static fields => ((fields.Length == 2) && (fields[0].Length > 0) && !fields[0].Contains(value: ' ')))
            .Select(selector: static fields => new AgentModel(DefaultEffort: null, Efforts: [], Name: fields[1].Trim(), Slug: fields[0].Trim()))];
        protected override void Read(JsonObject element, ReadState state) {
            switch (Text(node: element, member: "event")) {
                case "init":
                    state.Session ??= (Id(node: element, member: "conversation_id") ?? Id(node: element["init"], member: "conversation_id"));
                    state.Model ??= Text(node: (element["init"] ?? element), member: "model");
                    break;
                case "step_update":
                    var step = (element["step_update"] ?? element);

                    state.Session ??= Id(node: step, member: "conversation_id");
                    if (Text(node: step, member: "state") != "DONE") { break; }
                    switch (Text(node: step, member: "step_type")) {
                        case "tool":
                            var tool = step["tool_info"];

                            state.Activity = $"{(Text(node: tool, member: "name") ?? Text(node: step, member: "tool_name"))} {Clip(text: tool?["parameters"]?.ToJsonString(), length: 120)}";
                            if (tool?["error"] is { } failure) { state.Activity += $" failed: {Clip(text: (Text(node: failure, member: "message") ?? failure.ToJsonString()), length: 160)}"; }
                            break;
                        case "agent_response" when (Clip(text: Text(node: step, member: "text_delta")) is { Length: > 0 } said): state.Activity = said; break;
                    }
                    break;
                case "result":
                    var result = (element["result"] ?? element);

                    state.Session ??= Id(node: result, member: "conversation_id");
                    state.Finished = true;
                    state.Succeeded = (Text(node: result, member: "status") == "SUCCESS");
                    state.Message = (Text(node: result, member: "response") ?? state.Message);
                    state.Usage = result["usage"]?.DeepClone();
                    if (!state.Succeeded) { state.Error = $"{Text(node: result, member: "status")}: {Clip(text: (Text(node: result, member: "error") ?? result["error"]?.ToJsonString()), length: 400)}"; }
                    break;
            }
        }
    }
}
