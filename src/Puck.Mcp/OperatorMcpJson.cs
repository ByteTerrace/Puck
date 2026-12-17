using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using System.Text.Json.Serialization;

namespace Puck.Mcp;

// One typed value supplies structured content without an intermediate mutable DOM.
internal readonly record struct OperatorMcpResultMetadata(
    string? RequestId,
    string Status,
    string? Output,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsError,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ClearTranscript,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Truncated,
    OperatorMcpWorldRef? World,
    JsonElement? Data,
    OperatorMcpCommandResult[]? Commands,
    string? Closed
);
// One script line's answer; the caller wrote the script, so its one-based source line number names the command.
internal readonly record struct OperatorMcpCommandResult(
    int Line,
    string Status,
    string? Output,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ClearTranscript,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Truncated,
    JsonElement? Data
);
// The World a result came from: the attachment id and process id a call can name, what it runs, when it started, and what
// it withholds that the caller should know (an account it could only open read-only, a listener no one allowed).
internal readonly record struct OperatorMcpWorld(string AttachmentId, int ProcessId, string? Document, DateTimeOffset StartedUtc, string? Notice);
// What a console-backed result names of the World it reached, only when the call did not name one itself: the two ids a
// later call can name. The document and start time are puck_worlds' and puck_world_start's to report.
// A booting World has a process before it has an attachment, so an operation's World may name the process alone.
internal readonly record struct OperatorMcpWorldRef(string? AttachmentId, int ProcessId);
// One World puck_worlds lists: a running World that publishes an attachment, or one no call can reach (unreachable):
// this adapter started it but it answers on none, so it has no file to read its start time from, or it was built from
// other sources and speaks another control revision (reason).
internal readonly record struct OperatorMcpListedWorld(
    string? AttachmentId,
    int ProcessId,
    string? Document,
    DateTimeOffset? StartedUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Current,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Started,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Unreachable,
    string? Reason = null,
    string? Notice = null
);
// An operation puck_worlds lists: every pending one, then the few most recently ended, each with what it is, what it does,
// where it is (pending) or how it ended, how long since it was admitted, and the World it reached when known.
internal readonly record struct OperatorMcpOperationEntry(string OperationId, string Kind, string Summary, string Status, string? Stage, int ElapsedSeconds, DateTimeOffset? EndedUtc, OperatorMcpWorldRef? World);
// The adapter that answered: its process, the build it runs, where that build is installed, and its event log.
internal readonly record struct OperatorMcpAdapter(int ProcessId, string ModuleId, string Directory, string? Log);
// What puck_worlds answers: the session's whole view of its Worlds.
internal readonly record struct OperatorMcpWorldList(OperatorMcpListedWorld[] Worlds, OperatorMcpOperationEntry[] Operations, OperatorMcpAdapter Adapter);
// What puck_world_start and puck_world_stop answer: the World and the files its run keeps.
internal readonly record struct OperatorMcpWorldRun(
    string Status,
    string? Output,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsError,
    OperatorMcpWorld? World,
    int? ProcessId,
    string? Checkout,
    string? Build,
    string? StateDirectory,
    string? StdoutLog,
    string? StderrLog,
    int? ExitCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Killed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool LeaseReleased,
    string? OperationId,
    string? Stage,
    int? ElapsedSeconds
);
[JsonSerializable(typeof(OperatorMcpResultMetadata))]
[JsonSerializable(typeof(OperatorMcpWorldList))]
[JsonSerializable(typeof(OperatorMcpWorldRun))]
[JsonSerializable(typeof(RemoteMcpOptions))]
[JsonSerializable(typeof(RemoteAttachmentMetadata))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectNullableAnnotations = true, AllowDuplicateProperties = false)]
internal sealed partial class OperatorMcpJson : JsonSerializerContext {
    // Lazy SDK JsonNode parameters must be validated before typed dispatch, including malformed Unicode.
    internal static void ValidateParameters(JsonRpcMessage message) {
        if (message is not JsonRpcRequest { Params: { } parameters }) { return; }
        try { _ = parameters.ToJsonString(); } catch (Exception error) when ((error is InvalidOperationException or JsonException)) {
            throw new McpProtocolException(
                errorCode: McpErrorCode.InvalidParams,
                message: "Request parameters contain invalid JSON strings."
            );
        }
    }
}
