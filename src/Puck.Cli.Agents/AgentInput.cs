using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Puck.Cli.Agents;

/// <summary>One writer owns stdin. Only the peer's acknowledgment consumes a live correction. While one is in flight
/// (written, not yet acknowledged or refused) the CLI may still take it after its result, so the turn is not over;
/// <paramref name="settled"/> is told when it no longer is.</summary>
internal sealed class AgentInput(AgentRunRecord run, AgentTurnRecord launch, AgentMail mail, StreamWriter input, Action<string> note, Action settled) {
    private readonly Channel<JsonElement> m_replies = Channel.CreateUnbounded<JsonElement>();

    private int m_serial;
    private string? m_thread;
    private string? m_turn;
    private volatile string? m_pending;

    private bool m_steerable = true;

    private int m_number;

    private string m_text = string.Empty;

    public bool InFlight => (m_pending is not null);

    public void Observe(string line) {
        if (!line.StartsWith(value: '{')) { return; }
        try {
            using var document = JsonDocument.Parse(json: line);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object) { return; }
            if (root.TryGetProperty(propertyName: "id", value: out _) ||
                (root.TryGetProperty(propertyName: "isReplay", value: out var replay) && (replay.ValueKind == JsonValueKind.True))) {
                m_replies.Writer.TryWrite(item: root.Clone());
            }
        } catch (JsonException) { }
    }
    public async Task DeliverAsync(string prompt, CancellationToken cancellationToken) {
        try {
            if (run.Cli == AgentCli.Codex) {
                await RequestAsync(method: "initialize", args: new JsonObject {
                    ["clientInfo"] = new JsonObject { ["name"] = "puck", ["title"] = "Puck", ["version"] = "1" },
                }, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            } else {
                await WriteAsync(text: run.Cli.TurnInput(prompt: prompt), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                // agy consumes one complete conversation turn per line, with no in-turn steer.
                if (run.Cli == AgentCli.Antigravity) { return; }
            }
            using var poll = new PeriodicTimer(period: TimeSpan.FromMilliseconds(milliseconds: 250));

            do {
                while (m_replies.Reader.TryRead(item: out var reply)) {
                    if (!await ReceiveAsync(cancellationToken: cancellationToken, prompt: prompt, reply: reply).ConfigureAwait(continueOnCapturedContext: false)) { return; }
                }
                if ((m_pending is not null) || !m_steerable || ((m_turn is null) && (run.Cli == AgentCli.Codex))) { continue; }
                var (number, text) = mail.Waiting().FirstOrDefault();
                if (text is null) { continue; }
                text = mail.Compose(message: text, run: run);
                m_number = number;
                m_text = text;
                if (run.Cli == AgentCli.Codex) {
                    var args = Parameters(text: text);

                    args["expectedTurnId"] = m_turn;
                    await RequestAsync(args: args, cancellationToken: cancellationToken, method: "turn/steer").ConfigureAwait(continueOnCapturedContext: false);
                    m_pending = m_turn;
                } else {
                    var message = JsonNode.Parse(json: run.Cli.TurnInput(prompt: text))!;

                    m_pending = Guid.NewGuid().ToString();
                    message["uuid"] = m_pending;
                    await WriteAsync(text: (message.ToJsonString() + "\n"), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                }
            } while (await poll.WaitForNextTickAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false));
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
        } catch (Exception error) when ((error is IOException or JsonException or InvalidOperationException or KeyNotFoundException)) {
            note(obj: $"input ended: {error.Message}");
        } finally {
            Puck.Abstractions.ChildProcess.CloseInput(input: input);
            // A receipt and the final result can be in the same output buffer.
            // Process an already-read acknowledgment even if the result ended polling.
            while ((m_pending is not null) && m_replies.Reader.TryRead(item: out var last)) {
                if (Acknowledges(reply: last)) { Acknowledge(); }
            }
        }
    }

    private JsonObject Parameters(string text) => new() {
        ["threadId"] = m_thread,
        ["input"] = JsonNode.Parse(json: run.Cli.TurnInput(prompt: text)),
    };
    private async Task<bool> ReceiveAsync(JsonElement reply, string prompt, CancellationToken cancellationToken) {
        if (run.Cli == AgentCli.Claude) {
            if (Acknowledges(reply: reply)) { Acknowledge(); }
            return true;
        }
        var id = reply.GetProperty(propertyName: "id");

        if (reply.TryGetProperty(propertyName: "method", value: out var method)) {
            // A headless adapter cannot grant permission or answer on behalf of the owner.
            var refusal = new JsonObject {
                ["id"] = JsonNode.Parse(json: id.GetRawText()),
                ["error"] = new JsonObject { ["code"] = -32601, ["message"] = $"No interactive handler for {method.GetString()}" },
            };

            await WriteAsync(text: (refusal.ToJsonString() + "\n"), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            return true;
        }
        if ((id.ValueKind != JsonValueKind.Number) || (id.GetInt32() != m_serial)) { return true; }
        if (!reply.TryGetProperty(propertyName: "result", value: out var result)) {
            note(obj: $"Codex refused request {m_serial}: {AgentCli.Clip(text: reply.GetRawText())}");
            if (m_serial <= 3) { return false; }
            // A refused steer stays queued for the next turn; this one takes no more.
            m_steerable = false;
            m_pending = null;
            settled();
            return true;
        }
        switch (m_serial) {
            case 1:
                await WriteAsync(cancellationToken: cancellationToken, text: "{\"method\":\"initialized\"}\n").ConfigureAwait(continueOnCapturedContext: false);
                var args = new JsonObject { ["cwd"] = run.Worktree };
                if (launch.Session is { } session) { args["threadId"] = session; }
                if (run.Model is { Length: > 0 }) { args["model"] = run.Model; }
                await RequestAsync(method: ((launch.Session is null) ? "thread/start" : "thread/resume"), args: args, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                break;
            case 2:
                m_thread = result.GetProperty(propertyName: "thread").GetProperty(propertyName: "id").GetString();
                var start = Parameters(text: prompt);
                if (run.Effort is { Length: > 0 }) { start["effort"] = run.Effort; }
                await RequestAsync(args: start, cancellationToken: cancellationToken, method: "turn/start").ConfigureAwait(continueOnCapturedContext: false);
                break;
            case 3:
                m_turn = result.GetProperty(propertyName: "turn").GetProperty(propertyName: "id").GetString();
                break;
            default:
                if (Acknowledges(reply: reply)) { Acknowledge(); }
                break;
        }
        return true;
    }
    private bool Acknowledges(JsonElement reply) {
        if (m_pending is null) { return false; }
        if (run.Cli == AgentCli.Claude) {
            return (reply.TryGetProperty(propertyName: "uuid", value: out var uuid) && (uuid.ValueKind == JsonValueKind.String) && (uuid.GetString() == m_pending));
        }
        return (reply.TryGetProperty(propertyName: "id", value: out var id) && (id.ValueKind == JsonValueKind.Number) && id.TryGetInt32(value: out var serial) && (serial == m_serial)
            && reply.TryGetProperty(propertyName: "result", value: out var result) && (result.ValueKind == JsonValueKind.Object)
            && result.TryGetProperty(propertyName: "turnId", value: out var turn) && (turn.ValueKind == JsonValueKind.String) && (turn.GetString() == m_pending));
    }
    private void Acknowledge() {
        mail.Delivered(number: m_number, text: m_text);
        note(obj: $"message {m_number} accepted by {run.Cli.Name}");
        m_pending = null;
        settled();
    }
    private Task RequestAsync(string method, JsonObject args, CancellationToken cancellationToken) =>
        WriteAsync(text: (new JsonObject { ["id"] = ++m_serial, ["method"] = method, ["params"] = args }.ToJsonString() + "\n"), cancellationToken: cancellationToken);
    private async Task WriteAsync(string text, CancellationToken cancellationToken) {
        await input.WriteAsync(buffer: text.AsMemory(), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        await input.FlushAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
    }
}
