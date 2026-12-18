using System.Text.Json;
using System.Text.Json.Nodes;

using Puck.Abstractions;

namespace Puck.Cli.Agents;

public abstract partial class AgentCli {
    // Claude Code in print mode uses stream JSON on both pipes and echoes replay UUIDs.
    // Nobody answers a permission prompt, so one is denied rather than left waiting; the permission mode is the user's.
    private sealed class ClaudeCli : AgentCli {
        public override IReadOnlyList<string> Aliases { get; } = ["claude-code"];
        public override string BatonHint => "Claude Code runs headless. Keep checks in the foreground and use puck agents for other runs in this repository.";
        public override string Name => "claude";
        public override string Product => "Claude Code";
        public override IReadOnlyList<string> SignInArguments { get; } = ["auth", "status"];

        // Each turn reports its own usage: its result event sums the turn's requests, whose own usage its assistant events
        // carry.
        protected override bool UsageIsCumulative => false;

        // input_tokens counts only the prompt after its last cache breakpoint, beside what the request wrote to and read
        // from the cache: a recorded turn's three classes sum to its prompt, and each request reads back the prompt the
        // one before it read and wrote.
        protected override AgentTokens Tokens(JsonElement usage) => new(
            CacheReads: Count(member: "cache_read_input_tokens", node: usage),
            CacheWrites: Count(member: "cache_creation_input_tokens", node: usage),
            FreshInput: Count(member: "input_tokens", node: usage),
            Output: Count(member: "output_tokens", node: usage)
        );

        // Claude Code lists no models: its model option takes a family's alias (opus, sonnet, haiku, fable), which it
        // resolves itself to that family's newest model.
        public override (string? Model, string? Effort) ResolveFamily(string family, string? effort, IReadOnlyList<AgentModel> catalog) => (family, effort);
        public override IReadOnlyList<string> TurnArguments(AgentTurnLaunch launch) => [
            "--print", "--output-format", "stream-json", "--verbose", "--input-format", "stream-json", "--replay-user-messages", "--permission-prompts", "none",
            .. ((launch.Session is { } session) ? (string[])["--resume", session] : []),
            .. ModelAndEffort(launch: launch),
            .. launch.Extra,
        ];
        public override string TurnInput(string prompt) => (new JsonObject {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = prompt },
        }.ToJsonString() + "\n");
        public override bool SignedIn(ChildProcessResult result) {
            if (result.ExitCode != 0) { return false; }
            try {
                using var report = JsonDocument.Parse(json: result.Stdout);

                return (Flag(member: "loggedIn", node: report.RootElement) ?? false);
            } catch (JsonException) {
                return false;
            }
        }

        protected override AgentTurnReading Fold(AgentTurnReading reading, JsonElement element) {
            reading = reading with { Session = (reading.Session ?? Id(member: "session_id", node: element)) };
            switch (Text(member: "type", node: element)) {
                case "system" when (Text(member: "subtype", node: element) == "init"):
                    return reading with { Model = (reading.Model ?? Text(member: "model", node: element)) };
                // A rate limit that is not allowed is the provider refusing the account.
                case "rate_limit_event" when ((Member(member: "rate_limit_info", node: element) is var limit) &&
                    (Text(member: "status", node: limit) is { } status and not ("allowed" or "allowed_warning"))):
                    return reading with { Exhausted = (reading.Exhausted ?? $"rate limit {status} ({(Text(member: "rateLimitType", node: limit) ?? "unknown window")})") };
                case "assistant" when (Member(member: "content", node: Member(member: "message", node: element)) is { ValueKind: JsonValueKind.Array } content):
                    foreach (var block in content.EnumerateArray()) {
                        reading = Text(member: "type", node: block) switch {
                            "text" when (Text(member: "text", node: block) is var text) => reading with { Activity = Clip(text: text), Message = text },
                            "tool_use" => reading with { Activity = $"{Text(member: "name", node: block)} {Json(length: 120, member: "input", node: block)}" },
                            _ => reading,
                        };
                    }
                    return reading;
                // A message Claude takes after a result (one sent while it wrote its answer) opens another turn in the
                // same process, which ends with its own result.
                case "user" when (reading.Finished && (Flag(member: "isReplay", node: element) is true)):
                    return reading with { Finished = false, Succeeded = false };
                case "result":
                    var succeeded = ((Flag(member: "is_error", node: element) is false) && (Text(member: "subtype", node: element) == "success"));
                    // A resumed background task reports a zero-turn result before Claude starts our prompt.
                    if (succeeded && (Count(member: "num_turns", node: element) == 0)) { return reading; }
                    var said = Text(member: "result", node: element);

                    reading = reading with { Finished = true, Message = (said ?? reading.Message), Succeeded = succeeded, Usage = Usage(node: element) };
                    if (succeeded) { return reading; }
                    // A failed turn can still say "success" as its subtype (an API error is reported as is_error with subtype
                    // success), so the error is named by the subtype only when that is an error's, and otherwise by why the
                    // turn ended. A 429 from the API is the provider refusing the account, whatever the text says.
                    var kind = ((Text(member: "subtype", node: element) is { } subtype and not "success") ? subtype : (Text(member: "terminal_reason", node: element) ?? "error"));
                    var throttled = Member(member: "api_error_status", node: element) switch {
                        { ValueKind: JsonValueKind.Number } status => (status.GetRawText() == "429"),
                        { ValueKind: JsonValueKind.String } status => (status.GetString() == "429"),
                        _ => false,
                    };

                    return reading with {
                        Error = $"{kind}: {Clip(length: 400, text: said)}",
                        Exhausted = (reading.Exhausted ?? (throttled ? $"HTTP 429: {Clip(length: 200, text: said)}" : null)),
                    };
                default:
                    return reading;
            }
        }
    }
    // The app server accepts turn/steer. Stored exec events from earlier runs also feed the same reading.
    private sealed class CodexCli : AgentCli {
        public override IReadOnlyList<string> Aliases { get; } = ["openai-codex"];
        public override string BatonHint =>
            "You run in Codex's sandbox. It ends whatever a command leaves running when the command returns, and it may refuse writes outside this worktree until they are approved. To start, wait on or relay another agent, use the Operator's puck_agent_* tools, which run outside the sandbox, or puck agents with --wait.";
        public override IReadOnlyList<string>? ModelArguments { get; } = ["debug", "models"];
        public override string Name => "codex";
        public override string Product => "Codex";
        public override IReadOnlyList<string> SignInArguments { get; } = ["login", "status"];

        // Each turn reports the session's running total.
        protected override bool UsageIsCumulative => true;

        // Codex counts non-cached input as input minus reads. It exposes writes separately
        // but does not say whether those tokens overlap the non-cached count. Preserve a
        // nonzero write count without guessing how much of the remainder is fresh.
        protected override AgentTokens Tokens(JsonElement usage) {
            var reads = (Count(member: "cachedInputTokens", node: usage) ?? Count(member: "cached_input_tokens", node: usage));
            var writes = Count(member: "cache_write_input_tokens", node: usage);
            var fresh = ((Count(member: "inputTokens", node: usage) ?? Count(member: "input_tokens", node: usage)) - reads);

            // A report that counts more cache than input says nothing reliable of its fresh input.
            return new AgentTokens(
                CacheReads: reads,
                CacheWrites: writes,
                FreshInput: (((fresh >= 0) && (writes is null or 0)) ? fresh : null),
                Output: (Count(member: "outputTokens", node: usage) ?? Count(member: "output_tokens", node: usage))
            );
        }

        public override IReadOnlyList<string> TurnArguments(AgentTurnLaunch launch) {
            // Codex protects the resolved gitfile target separately, even with write access to its parent.
            // Layer one literal path into the named profile. A dotted CLI key would split ".git" into fields.
            var directory = AgentGit.RegisteredDirectory(launch: launch);

            return [
                "app-server", "--listen", "stdio://",
                .. ((directory is null) ? [] : (string[])["--config", $"permissions.puck.filesystem={{ {JsonValue.Create(value: directory).ToJsonString()} = \"write\" }}"]),
                .. launch.Extra,
            ];
        }
        public override string TurnInput(string prompt) => new JsonArray(new JsonObject { ["type"] = "text", ["text"] = prompt }).ToJsonString();
        public override IReadOnlyList<AgentModel> Models(string stdout) {
            try {
                using var catalog = JsonDocument.Parse(json: stdout);
                var root = catalog.RootElement;
                var listed = ((root.ValueKind == JsonValueKind.Object) ? ((Member(
                    member: "models",
                    node: root
                ) is { ValueKind: JsonValueKind.Array } models) ? models : Member(member: "data", node: root)) : root);

                return ((listed.ValueKind != JsonValueKind.Array) ? [] : [.. listed.EnumerateArray()
                    .Where(predicate: static model => (Text(member: "visibility", node: model) is null or "list"))
                    .Select(selector: static model => new AgentModel(
                        DefaultEffort: Text(member: "default_reasoning_level", node: model),
                        Efforts: Efforts(levels: Member(member: "supported_reasoning_levels", node: model)),
                        Name: Text(member: "display_name", node: model),
                        Slug: (Text(member: "slug", node: model) ?? string.Empty)
                    ))
                    .Where(predicate: static model => (model.Slug.Length > 0))]);
            } catch (JsonException) {
                return [];
            }

            // A level is listed by name, or as an object naming its effort.
            static string[] Efforts(JsonElement levels) => ((levels.ValueKind != JsonValueKind.Array) ? [] : [.. levels.EnumerateArray()
                .Select(selector: static level => level.ValueKind switch {
                    JsonValueKind.Object => Text(member: "effort", node: level),
                    JsonValueKind.String => level.GetString(),
                    _ => null,
                })
                .OfType<string>()]);
        }

        protected override AgentTurnReading Fold(AgentTurnReading reading, JsonElement element) {
            var payload = Member(member: "params", node: element);
            var item = Member(member: "item", node: payload);

            switch (Text(member: "method", node: element)) {
                case "thread/started":
                    return reading with { Session = Id(member: "id", node: Member(member: "thread", node: payload)) };
                case "turn/started":
                    return reading with { Session = (Id(member: "threadId", node: payload) ?? reading.Session) };
                case "thread/tokenUsage/updated":
                    var total = Member(member: "total", node: Member(member: "tokenUsage", node: payload));
                    return reading with { Usage = ((total.ValueKind == JsonValueKind.Object) ? total.Clone() : null) };
                case "item/started":
                case "item/completed":
                    return Text(member: "type", node: item) switch {
                        "agentMessage" when (Text(member: "text", node: item) is { Length: > 0 } message) => reading with { Message = message, Activity = Clip(text: message) },
                        "commandExecution" => reading with { Activity = Clip(text: Text(member: "command", node: item)) },
                        "fileChange" => reading with { Activity = "file change" },
                        "mcpToolCall" => reading with { Activity = Text(member: "tool", node: item) },
                        _ => reading,
                    };
                case "turn/completed":
                    var turn = Member(member: "turn", node: payload);
                    var success = (Text(member: "status", node: turn) == "completed");
                    return reading with {
                        Finished = true,
                        Succeeded = success,
                        Error = (success ? null : (Text(member: "message", node: Member(member: "error", node: turn)) ?? Text(member: "status", node: turn))),
                    };
            }
            if ((Member(member: "id", node: element).ValueKind == JsonValueKind.Number) && (Member(member: "error", node: element) is { ValueKind: JsonValueKind.Object } error)) {
                return reading with { Error = Text(member: "message", node: error) };
            }
            item = Member(member: "item", node: element);

            return Text(member: "type", node: element) switch {
                "thread.started" => reading with { Session = (reading.Session ?? Id(member: "thread_id", node: element)) },
                "item.started" or "item.completed" => Text(member: "type", node: item) switch {
                    "agent_message" when (Text(member: "text", node: item) is var said) => reading with { Activity = Clip(text: said), Message = said },
                    "command_execution" => reading with { Activity = $"{Clip(length: 120, text: Text(member: "command", node: item))} ({Text(member: "status", node: item)})" },
                    "file_change" => reading with { Activity = "file change" },
                    "mcp_tool_call" => reading with { Activity = $"{Text(member: "server", node: item)}/{Text(member: "tool", node: item)} ({Text(member: "status", node: item)})" },
                    "error" when (Text(member: "severity", node: item) != "warning") => reading with { Error = Clip(length: 400, text: Text(member: "message", node: item)) },
                    _ => reading,
                },
                "turn.completed" => reading with { Error = null, Finished = true, Succeeded = true, Usage = Usage(node: element) },
                "turn.failed" => reading with {
                    Error = Clip(length: 400, text: (Text(member: "message", node: Member(member: "error", node: element)) ?? Json(length: 400, member: "error", node: element))),
                    Finished = true,
                    Succeeded = false,
                },
                "error" => reading with { Error = Clip(length: 400, text: Text(member: "message", node: element)) },
                _ => reading,
            };
        }
    }
    // Antigravity: the prompt as one stream-json user event on standard input (closing the input ends the session after
    // the turn), the stream as stream-json; a continuation names the conversation.
    private sealed class AntigravityCli : AgentCli {
        public override IReadOnlyList<string> Aliases { get; } = ["antigravity"];
        public override string BatonHint =>
            "Keep the Antigravity sandbox on. Run checks in the foreground. A missing launcher needs a read_file grant for the user's .puck folder. Report refused operations, including writes to shared Git or caches, with the path and permission needed.";
        public override IReadOnlyList<string>? ModelArguments { get; } = ["models"];
        public override string Name => "agy";
        public override string Product => "Antigravity";
        public override IReadOnlyList<string> SignInArguments { get; } = ["login", "--status"];

        // Each turn reports the session's running total, summed over its model calls.
        protected override bool UsageIsCumulative => true;

        // input_tokens leaves out the cache's reads: a long session's cache_read_tokens is many times its input_tokens;
        // across a recorded turn's calls input plus reads grows as the prompt does, while input alone falls once the cache
        // warms; and total_tokens is input_tokens and output_tokens alone. The stream reports no cache writes, so they are
        // unknown.
        protected override AgentTokens Tokens(JsonElement usage) => new(
            CacheReads: Count(member: "cache_read_tokens", node: usage),
            CacheWrites: null,
            FreshInput: Count(member: "input_tokens", node: usage),
            Output: Count(member: "output_tokens", node: usage)
        );

        // Antigravity's slugs carry their effort (gemini-4-neon-xhigh): the newest of the family at the effort asked for,
        // which then needs no effort option; failing that, the family's newest with the effort passed beside it.
        public override (string? Model, string? Effort) ResolveFamily(string family, string? effort, IReadOnlyList<AgentModel> catalog) =>
            (((effort is not null) && (Newest(
                catalog: catalog,
                family: family,
                keep: words => string.Equals(a: words[^1], b: effort, comparisonType: StringComparison.OrdinalIgnoreCase)
            ) is { } exact))
                ? (exact.Slug, null)
                : (Newest(catalog: catalog, family: family, keep: null)?.Slug, effort));
        public override IReadOnlyList<string> TurnArguments(AgentTurnLaunch launch) => [
            "--input-format", "stream-json", "--output-format", "stream-json", "--settings", Permissions(worktree: launch.Worktree),
            .. ((launch.Session is { } session) ? (string[])["--conversation", session] : []),
            .. ModelAndEffort(launch: launch),
            .. launch.Extra,
        ];

        // agy matches the whole line on Windows. Preserve the account's allow/ask rules and
        // include its denials too, since a session override can replace an array.
        private static string Permissions(string worktree) {
            var profile = Environment.GetFolderPath(folder: Environment.SpecialFolder.UserProfile);
            var path = Path.Combine(path1: profile, path2: ".gemini/antigravity-cli/settings.json");
            var deny = ((File.Exists(path: path) ? JsonNode.Parse(json: File.ReadAllText(path: path), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })?["permissions"]?["deny"]?.DeepClone().AsArray() : null) ?? new JsonArray());

            deny.Add(value: @"command(regex:(?i).*\bgh\s+(pr\s+merge\b.*|api\s+.*merge.*))");
            deny.Add(value: @"command(regex:(?i).*\bgit\s+(stash\s+(drop|pop|clear)|reset\s+.*--hard|clean|checkout\s+--|push\s+(-f|--force|--force-with-lease|--force-if-includes|--mirror|--all|--branches|--delete|-d|--prune|origin\s+(HEAD:)?(refs/heads/)?main))(\s.*|=.*|$))");
            foreach (var entry in ReadOnlyExperimentalEntries(worktree: worktree)) { deny.Add(value: $"write_file({PuckPaths.Slashed(path: entry)})"); }
            return new JsonObject { ["permissions"] = new JsonObject { ["deny"] = deny } }.ToJsonString();
        }
        // experimental/ is read-only prior art except vNext, the next engine (AGENTS.md); agy's write_file rule covers a
        // path's whole subtree, so each other top-level entry is denied by name.
        private static IEnumerable<string> ReadOnlyExperimentalEntries(string worktree) {
            var experimental = Path.Combine(path1: worktree, path2: "experimental");

            return (Directory.Exists(path: experimental)
                ? Directory.EnumerateFileSystemEntries(path: experimental)
                    .Where(predicate: static entry => !string.Equals(a: Path.GetFileName(path: entry), b: "vNext", comparisonType: StringComparison.Ordinal))
                    .Order(comparer: StringComparer.Ordinal)
                : []);
        }

        public override string TurnInput(string prompt) => (new JsonObject { ["event"] = "user", ["message"] = new JsonObject { ["content"] = prompt } }.ToJsonString() + "\n");
        public override IReadOnlyList<AgentModel> Models(string stdout) => [.. stdout.Split(separator: '\n')
            .Select(selector: static line => line.TrimEnd(trimChar: '\r').Split(separator: '\t'))
            .Where(predicate: static fields => ((fields.Length == 2) && (fields[0].Length > 0) && !fields[0].Contains(value: ' ')))
            .Select(selector: static fields => new AgentModel(DefaultEffort: null, Efforts: [], Name: fields[1].Trim(), Slug: fields[0].Trim()))];

        protected override AgentTurnReading Fold(AgentTurnReading reading, JsonElement element) {
            switch (Text(member: "event", node: element)) {
                case "init":
                    var init = Member(member: "init", node: element);

                    return reading with {
                        Model = (reading.Model ?? Text(member: "model", node: ((init.ValueKind == JsonValueKind.Object) ? init : element))),
                        Session = (reading.Session ?? (Id(member: "conversation_id", node: element) ?? Id(member: "conversation_id", node: init))),
                    };
                case "step_update":
                    var step = Payload(element: element, name: "step_update");

                    reading = reading with { Session = (reading.Session ?? Id(member: "conversation_id", node: step)) };
                    if (Text(member: "state", node: step) != "DONE") { return reading; }
                    return Text(member: "step_type", node: step) switch {
                        "tool" => reading with { Activity = Tool(step: step) },
                        "agent_response" when (Clip(text: Text(member: "text_delta", node: step)) is { Length: > 0 } said) => reading with { Activity = said },
                        _ => reading,
                    };
                case "result":
                    var result = Payload(element: element, name: "result");
                    var succeeded = (Text(member: "status", node: result) == "SUCCESS");
                    var failure = (Text(member: "error", node: result) ?? Json(length: 400, member: "error", node: result));

                    return reading with {
                        Error = (succeeded ? reading.Error : $"{Text(member: "status", node: result)}: {Clip(length: 400, text: failure)}"),
                        Finished = true,
                        Message = (Text(member: "response", node: result) ?? reading.Message),
                        Session = (reading.Session ?? Id(member: "conversation_id", node: result)),
                        Succeeded = succeeded,
                        Usage = Usage(node: result),
                    };
                default:
                    return reading;
            }

            // An event's payload is nested under its name, or is the event itself.
            static JsonElement Payload(JsonElement element, string name) => ((Member(member: name, node: element) is { ValueKind: JsonValueKind.Object } nested) ? nested : element);
            static string Tool(JsonElement step) {
                var tool = Member(member: "tool_info", node: step);
                var called = $"{(Text(member: "name", node: tool) ?? Text(member: "tool_name", node: step))} {Json(length: 120, member: "parameters", node: tool)}";

                return ((Member(member: "error", node: tool) is { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) } failure)
                    ? $"{called} failed: {Clip(length: 160, text: (((failure.ValueKind == JsonValueKind.Object) ? Text(member: "message", node: failure) : null) ?? failure.GetRawText()))}"
                    : called);
            }
        }
    }
}
