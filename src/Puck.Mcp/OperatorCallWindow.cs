using System.Text.Json;
using System.Text.Json.Nodes;

using ModelContextProtocol.Protocol;

namespace Puck.Mcp;

/// <summary>
/// How long a call that waits for an operation may hold its answer before it must answer <c>pending</c>: just under
/// the time the client itself waits for a tool call, so the client's own deadline never turns a slow success into a
/// failure. The client's wait is the one its configuration names beside the server it starts (<c>puck mcp operator
/// --tool-timeout</c>, which each of this checkout's client configurations passes next to the client's own timeout),
/// else the client's known default by the name it gives at initialize, else <see cref="UnknownClientSeconds"/>. The
/// client-facing endpoint (the front, or a worker serving its client directly) decides it and hands it to the worker
/// with each call (<see cref="MetaKey"/>), since a worker behind a front sees only the front.
/// </summary>
internal static class OperatorCallWindow {
    /// <summary>The request metadata key a front hands its worker the window under, in milliseconds.</summary>
    internal const string MetaKey = "io.puck/callWindowMs";
    /// <summary>The seconds a client that names neither a configured wait nor a known default is assumed to wait: under
    /// the shortest default of the clients this checkout configures.</summary>
    internal const int UnknownClientSeconds = 55;
    /// <summary>The longest window a call may ask for, in milliseconds: the control transport's operation ceiling.</summary>
    internal const int MaxMilliseconds = Puck.Hosting.ControlLimits.TimeoutMilliseconds;

    // The tool-call wait each client waits by default when its configuration names none, by the name it gives at
    // initialize (src/Puck.Mcp/README.md, "Waiting for an operation", cites each): Claude Code's MCP_TOOL_TIMEOUT
    // default of 100,000,000 ms, whose 30-minute idle limit the progress notifications reset; Codex's tool_timeout_sec
    // documented default of 60 s (some builds allow 300 s), a wall clock no progress extends; Antigravity's timeoutSeconds default of 180 s.
    private static readonly (string Name, int Seconds)[] KnownDefaults = [
        ("claude-code", 100_000),
        ("codex-mcp-client", 60),
        ("antigravity", 180),
    ];

    /// <summary>The tools whose calls wait for an operation and so take a window.</summary>
    internal static bool Waits(string? tool) => tool is "puck_exec" or "puck_capture_frame" or "puck_test" or "puck_world_start" or "puck_wait" or "puck_agent_wait";

    /// <summary>Returns the window for a client: its configured wait, else its known default, else the unknown
    /// client's, less a margin for the answer to travel (a tenth, between five and thirty seconds).</summary>
    /// <param name="client">The client's initialize identity, or <see langword="null"/>.</param>
    /// <param name="configured">The client's configured wait (<c>--tool-timeout</c>), or <see langword="null"/>.</param>
    /// <returns>The window.</returns>
    internal static TimeSpan For(Implementation? client, TimeSpan? configured) {
        var known = ((client?.Name is { } name) ? KnownDefaults.FirstOrDefault(predicate: entry => name.StartsWith(value: entry.Name, comparisonType: StringComparison.OrdinalIgnoreCase)) : default);
        var seconds = (((configured is { } named) && (named > TimeSpan.Zero))
            ? (int)Math.Min(val1: named.TotalSeconds, val2: int.MaxValue)
            : ((known.Name is not null) ? known.Seconds : UnknownClientSeconds));
        var wait = TimeSpan.FromSeconds(value: Math.Min(val1: seconds, val2: (MaxMilliseconds / 1000)));
        var margin = TimeSpan.FromSeconds(value: Math.Clamp(value: (wait.TotalSeconds / 10d), min: 5d, max: 30d));

        return ((wait > margin) ? (wait - margin) : TimeSpan.FromSeconds(value: 1));
    }
    /// <summary>Returns the window a call asks for: its own <c>waitMs</c>, else the one its front handed down, else
    /// the client-facing endpoint's own.</summary>
    /// <param name="parameters">The call.</param>
    /// <param name="own">The window this endpoint decides for its own client.</param>
    /// <returns>The window.</returns>
    internal static TimeSpan Of(CallToolRequestParams? parameters, TimeSpan own) {
        if ((parameters?.Arguments is { } arguments) && arguments.TryGetValue(key: "waitMs", value: out var asked) && (asked.ValueKind == JsonValueKind.Number) && asked.TryGetInt64(value: out var milliseconds) && (milliseconds is >= 0 and <= MaxMilliseconds)) {
            return TimeSpan.FromMilliseconds(milliseconds: milliseconds);
        }
        if ((parameters?.Meta is { } meta) && meta.TryGetPropertyValue(propertyName: MetaKey, jsonNode: out var handed) && (handed is JsonValue value) && value.TryGetValue<long>(value: out var front) && (front is >= 0 and <= MaxMilliseconds)) {
            return TimeSpan.FromMilliseconds(milliseconds: front);
        }
        return own;
    }
    /// <summary>The client identity a request carries: the stateless revision's per-request <c>clientInfo</c>, else the
    /// one its session's initialize gave.</summary>
    /// <param name="parameters">The request.</param>
    /// <param name="session">The session's initialize identity, or <see langword="null"/>.</param>
    /// <returns>The identity, or <see langword="null"/>.</returns>
    internal static Implementation? ClientOf(RequestParams? parameters, Implementation? session) {
        if ((parameters?.Meta is { } meta) && meta.TryGetPropertyValue(propertyName: "io.modelcontextprotocol/clientInfo", jsonNode: out var info) && (info?["name"] is JsonValue name) && name.TryGetValue<string>(value: out var named)) {
            return new Implementation { Name = named, Version = ((info["version"] is JsonValue version) && version.TryGetValue<string>(value: out var text)) ? text : "" };
        }
        return session;
    }
}
