using Microsoft.Extensions.Options;
using Puck.Abstractions.Capture;
using Puck.Abstractions.Recording;
using Puck.Abstractions.Windowing;
using Puck.Commands;
using Puck.Hosting;
using Puck.Recording.Session;

namespace Puck.World;

/// <summary>
/// The recording console surface — <c>capture.start</c> / <c>capture.stop</c> / <c>capture.status</c>, the native-capture
/// control plane over the pipe. It resolves the boot recording document (<c>puck.recording.configuration.v1</c>, host-scope data) and
/// the platform's Media Foundation encoder ladder + WASAPI audio sources against real hardware, opening only what this
/// machine can encode and capture, and arms launcher-level frame capture. Every verb is Immediate (no simulation effect) and echoes
/// honestly: the negotiated codec, frames captured/dropped, audio track count and drops, bytes, and the output path;
/// declines are loud. A separate module keeps each class under its analyzer ceilings.
/// </summary>
/// <remarks>The launcher captures the exact root surface immediately before presentation. GPU surfaces are read back
/// through the active presenter's backend capability — synchronously, once per due captured frame, on the render thread.
/// It costs nothing until <c>capture.start</c> arms the controller; the frame counters and the <c>world.fps</c> verb reveal
/// the live impact (no cost figure is claimed without measurement).</remarks>
internal sealed class WorldRecordingCommandModule(
    FrameCaptureController capture,
    IVideoEncoderFactory videoEncoders,
    IAudioCaptureSourceFactory audioSources,
    RecordingSessionClock clock,
    RecordingDocumentSource source,
    IOptions<NativeWindowOptions> window,
    WorldHighlightDirector highlights
) : ICommandModule {
    private readonly FrameCaptureController m_capture = capture;
    private readonly IVideoEncoderFactory m_videoEncoders = videoEncoders;
    private readonly IAudioCaptureSourceFactory m_audioSources = audioSources;
    private readonly RecordingSessionClock m_clock = clock;
    private readonly RecordingDocumentSource m_source = source;
    private readonly IOptions<NativeWindowOptions> m_window = window;
    private readonly WorldHighlightDirector m_highlights = highlights;
    private static readonly CommandForms CaptureStartForms = CommandForms.Of(verb: "capture.start", "[<path>]", "frames <name> [<count>]");

    // The frames form writes a run of presented frames as images, the way a world's highlights rows do.
    private CommandResult StartFrames(WireArgs args) {
        var count = 1;

        if (
            (args.Count is < 2 or > 3) ||
            args[1].IsWhiteSpace() ||
            ((args.Count == 3) && (!args.TryInt(index: 2, value: out count) || (count < 1) || (count > WorldHighlightCapacity.MaxFrames)))
        ) {
            return CaptureStartForms.Refuse(got: ((args.Count > 1) ? args[1].ToString() : null));
        }

        var name = args[1].ToString();

        if (name.Any(predicate: static letter => (!char.IsAsciiLetterOrDigit(c: letter) && (letter is not ('-' or '_'))))) {
            return CommandResult.Error(output: $"[capture.start: '{name}' may hold only ASCII letters, digits, '-' and '_']");
        }

        return (m_highlights.TryArm(frames: count, name: name, reason: out var reason)
            ? new CommandResult(Output: $"[capture.start: writing {count} frame(s) -> {Path.Combine(path1: m_highlights.Directory, path2: reason)}-*.png]")
            : CommandResult.Error(output: $"[capture.start: declined — {reason}]")
        );
    }
    private CommandResult Start(WireArgs args) {
        if ((args.Count > 0) && args[0].Equals(other: "frames", comparisonType: StringComparison.Ordinal)) {
            return StartFrames(args: args);
        }
        if (args.Count > 1) {
            return CaptureStartForms.Refuse(got: args[1].ToString());
        }

        if (m_capture.IsArmed) {
            return CommandResult.Error(output: $"[capture.start: already recording -> {(m_capture.CurrentSink as RecordingSession)?.OutputPath}]");
        }

        var document = m_source.Document;

        if (
            (args.Count == 1) &&
            !args[0].IsWhiteSpace()
        ) {
            document = document with { Output = args[0].ToString() };
        }

        // Re-anchor the shared clock at capture start; the session stamps video against the same clock the WASAPI
        // sources were handed (the frozen factory has no per-session hook).
        m_clock.ResetEpochToNow();

        // The track takes the presented surface's size, which can differ from the window's requested one (a window's
        // frame and title bar take part of it); before any frame it falls back to the request.
        var (presentedWidth, presentedHeight) = m_capture.LastSurfaceExtent;
        // NV12 needs an even extent, so an odd one loses its last row or column.
        var sourceWidth = (((presentedWidth > 0)
            ? presentedWidth
            : ((int)m_window.Value.Width)
        ) & ~1);
        var sourceHeight = (((presentedHeight > 0)
            ? presentedHeight
            : ((int)m_window.Value.Height)
        ) & ~1);
        var created = RecordingSession.TryCreate(
            options: new RecordingSessionOptions {
                AudioSourceFactory = m_audioSources,
                Clock = m_clock,
                Document = document,
                SourceHeight = sourceHeight,
                SourceWidth = sourceWidth,
                VideoEncoderFactory = m_videoEncoders,
            },
            session: out var session,
            reason: out var reason
        );

        if (
            !created ||
            (session is null)
        ) {
            return CommandResult.Error(output: $"[capture.start: declined — {reason}]");
        }

        m_capture.Arm(
            sink: session,
            options: new CaptureOptions {
                FrameRate = (document.Video?.FrameRate ?? 60),
                MaxFrames = 0,
            }
        );

        var notes = (string.IsNullOrWhiteSpace(value: reason)
            ? "full"
            : reason
        );
        var status = session.Snapshot();

        return new CommandResult(Output: $"[capture.start: recording -> {session.OutputPath} | codec {session.CodecLanded} | audio tracks {status.AudioTrackCount} | {notes}]");
    }
    private CommandResult Status(WireArgs args) {
        if (CommandResult.RequireNoArguments(
            args: args,
            verb: "capture.status"
        ) is { } refusal) {
            return refusal;
        }

        var origin = m_source.SourcePath;

        if (m_capture.CurrentSink is not RecordingSession session) {
            return new CommandResult(Output: $"[capture.status: idle | document {origin} | readback synchronous presenter readback per captured GPU frame while recording | {m_highlights.Describe()}]");
        }

        var status = session.Snapshot();
        var fault = ((m_capture.Fault is { } exception)
            ? $" | capture fault {exception.Message}"
            : string.Empty
        );

        return new CommandResult(Output: ((string)$"[capture.status: recording -> {status.OutputPath} | codec {status.CodecLanded} | frames {status.FramesCaptured}/{status.FramesDropped} dropped | audio tracks {status.AudioTrackCount} drops {status.AudioSamplesDropped} | bytes {status.BytesWritten} | document {origin} | readback synchronous presenter readback per captured GPU frame{fault}]"));
    }
    private CommandResult Stop(WireArgs args) {
        if (CommandResult.RequireNoArguments(
            args: args,
            verb: "capture.stop"
        ) is { } refusal) {
            return refusal;
        }

        if (m_capture.CurrentSink is not RecordingSession session) {
            return CommandResult.Error(output: "[capture.stop: not recording]");
        }

        _ = m_capture.Disarm();

        // Snapshot the counters before finalizing (Stop disposes the muxer's stream, which the byte count reads); the
        // final byte size is then taken from the closed file on disk.
        var status = session.Snapshot();

        session.Stop();

        var bytes = TryFileLength(path: session.OutputPath);

        return new CommandResult(Output: $"[capture.stop: wrote {session.OutputPath} | codec {status.CodecLanded} | frames {status.FramesCaptured}/{status.FramesDropped} dropped | audio drops {status.AudioSamplesDropped} | bytes {bytes}]");
    }
    private static long TryFileLength(string path) {
        try {
            return new FileInfo(fileName: path).Length;
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return 0L;
        }
    }

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "capture.start",
            description: $"Starts a native recording (Immediate): {CaptureStartForms.Spelling}. It loads the boot recording document (or the given output path), resolves the AV1->H.264 encoder ladder and mic+loopback audio against this machine, arms frame capture, and echoes the negotiated codec and any declines. The frames form writes the next <count> presented frames (1 when omitted) as PNG images named <name> under the host's highlight directory, as a world's highlights rows do, and stops by itself.",
            forms: CaptureStartForms,
            handler: (_, args) => Start(args: args)
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "capture.stop",
            description: "Stops the active recording (Immediate): drains and finalizes the container (final cluster, cues, patched duration) and echoes the output path, negotiated codec, frames captured/dropped, audio drops, and byte size.",
            handler: (_, args) => Stop(args: args)
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "capture.status",
            description: "Reports the recording state (Immediate): running/idle, the negotiated codec, frames captured/dropped, audio tracks and drops, bytes written, the output path, and the source document; while idle, the world's highlights rows, the frame runs written and passed over, and where they go.",
            handler: (_, args) => Status(args: args)
        );
    }

}
