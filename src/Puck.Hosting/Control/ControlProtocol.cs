using Puck.Networking;
using System.Text.Json.Serialization;

namespace Puck.Hosting;

/// <summary>Private local-control wire limits. These bound transport memory, not simulation values.</summary>
public static class ControlLimits {
    /// <summary>Maximum nonblank, noncomment lines in one console script.</summary>
    public const int ScriptLines = 64;
    /// <summary>Maximum length of one console line or script, in UTF-16 code units.</summary>
    public const int CommandCharacters = 8192;
    /// <summary>Maximum completed PNG file size, in bytes.</summary>
    public const int ImageBytes = ((16 * 1024) * 1024);
    /// <summary>Maximum console output length, in UTF-16 code units. Output up to this length is delivered whole; longer
    /// output is cut to it with a truncation marker (<see cref="ControlResponse.Bounded()"/>). JSON escapes a code unit to
    /// at most six bytes, so the largest output encodes to 6 MiB, inside <see cref="ResponseBytes"/>.</summary>
    public const int OutputCharacters = (1024 * 1024);
    /// <summary>Maximum UTF-8 request JSON payload, in bytes, excluding the shared frame prefix.</summary>
    public const int RequestBytes = (16 * 1024);
    /// <summary>Maximum UTF-8 response JSON payload, including base64 image data but excluding the shared frame prefix.</summary>
    public const int ResponseBytes = ((24 * 1024) * 1024);
    /// <summary>Maximum explicit request deadline in wall-clock milliseconds: one hour. A request is one operation, and its
    /// deadline is the operation's own, never a caller's patience: a caller that stops waiting sooner keeps the
    /// operation and its connection, so a long hold (a bake, a far tick) answers when it ends.</summary>
    public const int TimeoutMilliseconds = 3_600_000;
    /// <summary>Maximum length of a request's key, in characters.</summary>
    public const int KeyCharacters = 64;
}
/// <summary>A single request. IDs increase strictly within one connection; operations are exec, capture, or outcome,
/// which answers what an earlier request came to.</summary>
/// <param name="Id">Positive decimal sequence, starting at one.</param>
/// <param name="Operation">The operation discriminator.</param>
/// <param name="Command">A console line or newline-separated script for exec; otherwise null.</param>
/// <param name="TimeoutMilliseconds">Deadline on the serving host's clock, from one through the transport ceiling,
/// or <see cref="Timeout.Infinite"/> for a keyed operation that lasts until completion or disconnect.</param>
/// <param name="Capture">How a capture reads the frame, or <see langword="null"/> for one settled frame; always
/// <see langword="null"/> for other operations.</param>
/// <param name="Key">The caller's own name for this exec or capture, unique across connections, or
/// <see langword="null"/>. The host keeps a keyed request's outcome until its caller has read the answer, so a later
/// connection can ask for it: an outcome request names that key. One to <see cref="ControlLimits.KeyCharacters"/>
/// ASCII letters, digits and hyphens.</param>
public sealed record ControlRequest(long Id, string Operation, string? Command, int TimeoutMilliseconds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ControlCapture? Capture = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Key = null) {
    internal (int Line, string Command)[] ReadCommands() {
        List<(int, string)> commands = [];
        using var reader = new StringReader(s: (Command ?? string.Empty));
        var number = 0;

        while (reader.ReadLine() is { } line) {
            number++;
            if (!string.IsNullOrWhiteSpace(value: line) && !line.AsSpan().TrimStart().StartsWith(value: "#")) {
                commands.Add(item: (number, line));
            }
        }
        return [.. commands];
    }
}
/// <summary>How a capture request reads the render chain's frames.</summary>
/// <param name="Mode"><c>settled</c>: one still, holding presentation while temporal views converge over it.
/// <c>presented</c>: the frames the display shows next, read as presented, holding and settling nothing.</param>
/// <param name="Frames">The frames a presented capture reads, 1 through
/// <see cref="Abstractions.Presentation.FrameCaptureRequest.MaxPresentedFrames"/>; one for a settled capture. A burst
/// of more than one is written to files on the serving host and answered as a report, with no image.</param>
/// <param name="Region">The region a presented capture measures each frame's difference over, as <c>x y width
/// height</c> fractions of the frame, or <see langword="null"/> for the whole frame.</param>
/// <param name="Tick">The simulation tick a settled capture is pinned to: the session holds until the world has
/// completed it and arms the capture before the next tick steps, so the still shows exactly that tick; a tick already
/// completed refuses. <see langword="null"/> captures the last tick completed when the request reaches the pump.</param>
public sealed record ControlCapture(string Mode, int Frames = 1,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double[]? Region = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ulong? Tick = null) {
    /// <summary>The settled mode's name.</summary>
    public const string Settled = "settled";
    /// <summary>The presented mode's name.</summary>
    public const string Presented = "presented";

    /// <summary>Gets whether the capture is a presented burst of more than one frame, answered as a report with no
    /// image.</summary>
    [JsonIgnore]
    public bool IsBurst => (Frames > 1);

    /// <summary>Returns why the options are not a capture's, or <see langword="null"/> when they are.</summary>
    /// <returns>The refusal, or <see langword="null"/>.</returns>
    public string? RefusalOf() {
        if (Mode is not (Settled or Presented)) {
            return "Capture mode must be settled or presented.";
        }
        if ((Frames < 1) || (Frames > Abstractions.Presentation.FrameCaptureRequest.MaxPresentedFrames)) {
            return $"Capture frames must be 1..{Abstractions.Presentation.FrameCaptureRequest.MaxPresentedFrames}.";
        }
        if ((Mode == Settled) && ((Frames != 1) || (Region is not null))) {
            return "A settled capture is one frame and takes no region; frames and region are presented options.";
        }
        if ((Mode == Presented) && (Tick is not null)) {
            return "A presented capture reads the frames the display shows next and takes no tick; tick is a settled option.";
        }
        if (Region is { } region) {
            return ((region.Length != 4)
                ? "Capture region must be four numbers: x, y, width, height."
                : ((Abstractions.Presentation.FrameCaptureRegion.RefusalOf(height: region[3], width: region[2], x: region[0], y: region[1]) is { } refusal)
                    ? $"Capture region: {refusal}."
                    : null));
        }

        return null;
    }
}
/// <summary>A correlated console result or completed PNG. Completion is never an authoritative mutation receipt.</summary>
/// <param name="Id">The host request sequence, or zero for a local admission refusal that sent no request.</param>
/// <param name="Status">completed, submitted, refused, or unknown (effects may already have occurred).</param>
/// <param name="Output">Console output or refusal detail.</param>
/// <param name="IsError">Whether the operation reports an error.</param>
/// <param name="ClearTranscript">Whether the console handler requested transcript clearing.</param>
/// <param name="Png">Completed PNG bytes, or null. Absent images are omitted from the wire.</param>
/// <param name="Truncated">Whether <paramref name="Output"/> is the head of a longer console output, cut to
/// <see cref="ControlLimits.OutputCharacters"/> and ending in a marker that names the full length. The status still
/// reports the command's own outcome.</param>
/// <param name="Commands">Per-line answers for a multiline script, otherwise null.</param>
public sealed record ControlResponse(long Id, string Status, string Output, bool IsError = false, bool ClearTranscript = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] byte[]? Png = null, bool Truncated = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ControlCommandResult[]? Commands = null) {
    /// <summary>Returns this response with output that fits <see cref="ControlLimits.OutputCharacters"/>: the response
    /// itself when its output fits, otherwise a copy whose output is the longest head that fits beside a marker naming
    /// the full length, marked <see cref="Truncated"/>. A long result is a completed read, never an unknown outcome, so
    /// the status, error flag and transcript request are kept.</summary>
    /// <returns>A response whose output is within the limit.</returns>
    public ControlResponse Bounded() => BoundedTo(maximumCharacters: ControlLimits.OutputCharacters);

    // A script shares the output budget across its lines, reserving room for the remaining truncation markers.
    internal ControlResponse BoundedTo(int maximumCharacters) {
        if (
            (Output is null) ||
            (Output.Length <= maximumCharacters)
        ) {
            return this;
        }

        var budget = ((maximumCharacters == ControlLimits.OutputCharacters)
            ? $"the {ControlLimits.OutputCharacters}-character limit"
            : $"the remaining script output budget of {maximumCharacters} characters");
        var marker = string.Create(
            provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $"\n[control: output truncated; its {Output.Length} characters exceed {budget}. Narrow the command to read the rest, such as help <prefix> or a counter source.]"
        );
        var kept = (maximumCharacters - marker.Length);

        // A cut between the halves of a surrogate pair would leave an unpaired surrogate that JSON cannot carry.
        if (char.IsHighSurrogate(c: Output[(kept - 1)])) {
            kept--;
        }

        return (this with { Output = string.Concat(str0: Output.AsSpan(length: kept, start: 0), str1: marker), Truncated = true });
    }

    /// <summary>Checks correlation, outcome semantics and bounded image/output data before exposing a host result.</summary>
    /// <param name="request">The admitted request that produced this response.</param>
    /// <returns>Whether the response satisfies the control contract.</returns>
    public bool IsValidFor(ControlRequest request) => ((Id == request.Id) && (Output is not null) && (Output.Length <= ControlLimits.OutputCharacters) &&
        ((Commands is null) || ((request.Operation is "exec" or "outcome") && (Commands.Length is > 0 and <= ControlLimits.ScriptLines) &&
            Commands.All(predicate: line => ((line is not null) && (line.Line > 0) && (line.Command is not null) && (line.Output is not null) &&
                (line.IsError ? ((line.Status == "refused") || ((line.Status == "unknown") && (request.Operation == "outcome"))) : (line.Status is "completed" or "submitted")))) &&
            (Commands.Sum(selector: static line => ((long)line.Output.Length)) <= ControlLimits.OutputCharacters))) &&
        (IsError
        ? (Status is "refused" or "unknown")
        : (Status is "completed" or "submitted")) &&
        ((Png is null)
        ? ((request.Operation != "capture") || IsError || (request.Capture is { IsBurst: true }))
        : ((request.Operation is "capture" or "outcome") && (request.Capture is not { IsBurst: true }) && !IsError && (Status == "completed") && !ClearTranscript && !Truncated && (Png.Length is > 0 and <= ControlLimits.ImageBytes))));
}
/// <summary>One executed script line's settled answer. Blank and comment lines have no entry.</summary>
/// <param name="Line">One-based line number in the submitted script.</param>
/// <param name="Command">The submitted console line.</param>
/// <param name="Status">Completed, submitted or refused; in an outcome, also unknown for a line not yet settled.</param>
/// <param name="Output">The line's bounded output.</param>
/// <param name="IsError">Whether the line was refused, never ran, or has not settled.</param>
/// <param name="ClearTranscript">Whether the line requested a cleared transcript.</param>
/// <param name="Truncated">Whether the line's output exceeded its remaining script budget.</param>
public sealed record ControlCommandResult(int Line, string Command, string Status, string Output, bool IsError, bool ClearTranscript, bool Truncated);
/// <summary>One authenticated connection's host operations. Calls are serial; disposal closes only this ingress.</summary>
public interface IControlSession : IDisposable {
    /// <summary>Runs one bounded request. Cancellation ends this call without an answer; what the work already
    /// dispatched came to is the request's <see cref="Outcome"/>.</summary>
    /// <param name="request">The admitted request.</param>
    /// <param name="cancellationToken">The connection and request deadline.</param>
    /// <returns>The operation's correlated result.</returns>
    Task<ControlResponse> ExecuteAsync(ControlRequest request, CancellationToken cancellationToken);
    /// <summary>Gets what the request most recently passed to <see cref="ExecuteAsync"/> came to, set by the time that
    /// call returns its task and readable after the session closes; <see langword="null"/> when that request was
    /// refused admission, or for a session that keeps no outcome.</summary>
    IControlOutcome? Outcome => null;
}

[JsonSerializable(typeof(ControlRequest))]
[JsonSerializable(typeof(ControlResponse))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 8, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false)]
internal sealed partial class ControlJson : JsonSerializerContext;
// Host operation dialect over the shared Networking grammar. Caps below count JSON payload bytes.
internal static class ControlWire {
    internal const byte RequestKind = 1;
    internal const byte ResponseKind = 2;

    internal static async Task<ReadOnlyMemory<byte>?> ReadAsync(Stream stream, byte kind, int maximumBytes, CancellationToken token) {
        var frame = await WireFrame.ReadAsync(
            ct: token,
            maxFrameBytes: checked((maximumBytes + WireFrame.PrefixBytes)),
            stream: stream
        ).ConfigureAwait(continueOnCapturedContext: false);

        if (frame.Failure.Refusal == WireRefusal.ConnectionClosed) { return null; }
        if (
            frame.Failure.IsRefusal ||
            (frame.Kind != kind) ||
            frame.Body.IsEmpty
        ) { throw new InvalidDataException(message: "Invalid control frame."); }
        return frame.Body;
    }
    internal static Task WriteAsync(Stream stream, byte kind, ReadOnlyMemory<byte> payload, int maximumBytes, CancellationToken token) {
        if (
            payload.IsEmpty ||
            (payload.Length > maximumBytes)
        ) { throw new InvalidDataException(message: "Control frame exceeds its size limit."); }
        return WireFrame.WriteAsync(
            body: payload,
            ct: token,
            kind: kind,
            stream: stream
        );
    }
}
