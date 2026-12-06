using Microsoft.Extensions.Options;
using Puck.Abstractions.Capture;
using Puck.Abstractions.Recording;
using Puck.Abstractions.Windowing;
using Puck.Commands;
using Puck.Hosting;
using Puck.Launcher;
using Puck.Recording.Document;
using Puck.Recording.Session;
using Puck.World.Client;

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
    WorldHighlightDirector highlights,
    PresentPacingControl pacing,
    WorldClient client,
    WorldPresentationProbe probe
) : ICommandModule {
    // The name the presentation observation is held under while a recording writes its camera track.
    private const string TrackHolder = "capture.start";

    private static readonly CommandForms CaptureStartForms = CommandForms.Of(verb: "capture.start", "[<path>] [document <config>] [clock wall|sim] [clean]", "frames <name> [<count>]");

    private readonly IAudioCaptureSourceFactory m_audioSources = audioSources;
    private readonly FrameCaptureController m_capture = capture;
    private readonly RecordingSessionClock m_clock = clock;
    private readonly WorldHighlightDirector m_highlights = highlights;
    private readonly PresentPacingControl m_pacing = pacing;
    private readonly RecordingDocumentSource m_source = source;
    private readonly IVideoEncoderFactory m_videoEncoders = videoEncoders;
    private readonly IOptions<NativeWindowOptions> m_window = window;

    private RecordingClock? m_activeClock;
    private string? m_activeOrigin;
    private bool m_lockedByCapture;
    private bool m_lockstepBeforeCapture;

    // Arms the presentation observation over the recording, so its camera poses are kept beside the video it writes. An
    // observation a person armed (world.view.trace) is never taken over: the track is then not recorded, and the note says so.
    private string ArmCameraTrack() {
        if (probe.Observer is not null) {
            return "camera track skipped: world.view.trace is armed";
        }

        try {
            _ = probe.BeginNow(client: client, holder: TrackHolder, seconds: null);

            return "camera track";
        } catch (ArgumentOutOfRangeException exception) {
            return $"camera track skipped: {exception.Message}";
        }
    }
    // Ends the observation the recording held and writes its track beside the video, `<video path>.camera.json`.
    private string FinishCameraTrack(string videoPath) {
        if (probe.Holder != TrackHolder) {
            return string.Empty;
        }

        probe.End();

        var written = WorldPresentationTraceFile.TryWrite(path: $"{videoPath}.camera.json", probe: probe, problem: out var problem, samples: out var samples);

        return ((written is null)
            ? $" | camera track not written: {problem}"
            : $" | camera track {written} ({samples} ticks)");
    }
    private static string FormatClock(RecordingClock clock) => ((clock == RecordingClock.Sim) ? "sim" : "wall");
    private static bool TryParseStartArgs(
        in WireArgs args,
        out string? outputPath,
        out string? documentSpec,
        out RecordingClock? clockOverride,
        out bool clean,
        out CommandResult refusal
    ) {
        outputPath = null;
        documentSpec = null;
        clockOverride = null;
        clean = false;
        refusal = default;

        for (var index = 0; (index < args.Count); index++) {
            var token = args[index];

            if (token.IsWhiteSpace()) {
                refusal = CaptureStartForms.Refuse(args: in args);

                return false;
            }

            if (token.Equals(comparisonType: StringComparison.Ordinal, other: "document")) {
                if (documentSpec is not null) {
                    refusal = CaptureStartForms.Refuse(args: in args, got: token.ToString());

                    return false;
                }
                if (((index + 1) >= args.Count) || args[(index + 1)].IsWhiteSpace()) {
                    refusal = CaptureStartForms.Refuse(args: in args);

                    return false;
                }

                documentSpec = args[++index].ToString();
            } else if (token.Equals(comparisonType: StringComparison.Ordinal, other: "clock")) {
                if (clockOverride is not null) {
                    refusal = CaptureStartForms.Refuse(args: in args, got: token.ToString());

                    return false;
                }
                if ((index + 1) >= args.Count) {
                    refusal = CaptureStartForms.Refuse(args: in args);

                    return false;
                }

                var clockToken = args[++index];

                if (clockToken.Equals(comparisonType: StringComparison.Ordinal, other: "wall")) {
                    clockOverride = RecordingClock.Wall;
                } else if (clockToken.Equals(comparisonType: StringComparison.Ordinal, other: "sim")) {
                    clockOverride = RecordingClock.Sim;
                } else {
                    refusal = CaptureStartForms.Refuse(args: in args, got: clockToken.ToString());

                    return false;
                }
            } else if (token.Equals(comparisonType: StringComparison.Ordinal, other: "clean")) {
                if (clean) {
                    refusal = CaptureStartForms.Refuse(args: in args, got: token.ToString());

                    return false;
                }

                clean = true;
            } else if (outputPath is null) {
                outputPath = token.ToString();
            } else {
                refusal = CaptureStartForms.Refuse(args: in args, got: token.ToString());

                return false;
            }
        }

        return true;
    }
    // The frames form writes a run of presented frames as images, the way a world's highlights rows do.
    private CommandResult StartFrames(WireArgs args) {
        if (args.Count < 2) {
            return CaptureStartForms.Refuse(args: in args);
        }
        if (args.Count > 3) {
            return CaptureStartForms.Refuse(args: in args, got: args[3].ToString());
        }
        if (args[1].IsWhiteSpace()) {
            return CaptureStartForms.Refuse(args: in args, got: args[1].ToString());
        }

        var count = 1;

        if ((args.Count == 3) && (!args.TryInt(index: 2, value: out count) || (count < 1) || (count > WorldHighlightCapacity.MaxFrames))) {
            return CaptureStartForms.Refuse(args: in args, got: args[2].ToString());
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
    private CommandResult Start(Principal principal, WireArgs args) {
        if ((args.Count > 0) && args[0].Equals(comparisonType: StringComparison.Ordinal, other: "frames")) {
            return StartFrames(args: args);
        }
        if (!TryParseStartArgs(
            args: in args,
            clean: out var clean,
            clockOverride: out var clockOverride,
            documentSpec: out var documentSpec,
            outputPath: out var outputPath,
            refusal: out var refusal
        )) {
            return refusal;
        }
        if ((outputPath is not null) && (CommandAudience.Local.RefuseForm(principal: principal, verb: "capture.start", form: "<path> writes on the host's machine") is { } pathRefusal)) {
            return pathRefusal;
        }

        if (m_capture.IsArmed) {
            return CommandResult.Error(output: ((m_capture.CurrentSink is RecordingSession active)
                ? $"[capture.start: already recording -> {active.OutputPath}]"
                : "[capture.start: declined — frame capture is already armed]"));
        }

        RecordingDocument document;
        string origin;

        if (documentSpec is not null) {
            if (!RecordingDocumentLoader.TryLoadFromCommand(
                document: out var loaded,
                reason: out var loadReason,
                resolvedOrigin: out origin,
                spec: documentSpec
            ) || (loaded is null)) {
                return CommandResult.Error(output: $"[capture.start: declined — {loadReason}]");
            }

            document = loaded;
        } else {
            document = m_source.Document;
            origin = (m_source.SourcePath ?? "(baked default)");
        }

        if (outputPath is not null) {
            document = document with { Output = outputPath };
        }
        if (clean) {
            document = document with { Audio = null, Overlays = null };
        }
        if (clockOverride is { } clockKind) {
            document = ((clockKind == RecordingClock.Sim)
                ? (document with { Audio = null, Clock = RecordingClock.Sim })
                : (document with { Clock = RecordingClock.Wall }));
        }

        if (!RecordingDocumentValidator.TryValidate(
            document: document,
            reason: out var validationReason
        )) {
            return CommandResult.Error(output: $"[capture.start: declined — {validationReason}]");
        }

        // Re-anchor the shared clock at capture start; the session stamps video against the same clock the WASAPI
        // sources were handed (the frozen factory has no per-session hook).
        m_clock.ResetEpochToNow();

        // The track takes the presented surface's size, which can differ from the window's requested one (a window's
        // frame and title bar take part of it); before any frame it falls back to the request.
        var (presentedWidth, presentedHeight) = m_capture.LastSurfaceExtent;
        var sourceWidth = ((presentedWidth > 0)
            ? presentedWidth
            : ((int)m_window.Value.Width)
        );
        var sourceHeight = ((presentedHeight > 0)
            ? presentedHeight
            : ((int)m_window.Value.Height)
        );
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

        var engagedLockstep = false;

        try {
            if (document.Clock == RecordingClock.Sim) {
                m_lockstepBeforeCapture = m_pacing.TickLocked;
                m_lockedByCapture = true;
                engagedLockstep = true;
                m_pacing.SetTickLocked(locked: true);
            }

            m_activeOrigin = origin;
            m_activeClock = document.Clock;
            m_capture.Arm(
                sink: session,
                options: new CaptureOptions {
                    FrameRate = (document.Video?.FrameRate ?? 60),
                    MaxFrames = 0,
                }
            );
        } catch {
            if (engagedLockstep) {
                m_pacing.SetTickLocked(locked: m_lockstepBeforeCapture);
                m_lockedByCapture = false;
            }

            m_activeOrigin = null;
            m_activeClock = null;
            session.Dispose();

            throw;
        }

        // The camera track's seconds count from here, the instant after the session clock's epoch that video and audio
        // stamp against.
        var track = ArmCameraTrack();
        var notes = (string.IsNullOrWhiteSpace(value: reason)
            ? "full"
            : reason
        );
        var status = session.Snapshot();
        var clockLabel = FormatClock(clock: document.Clock);

        return new CommandResult(Output: $"[capture.start: recording -> {session.OutputPath} | codec {session.CodecLanded} | clock {clockLabel} | audio tracks {status.AudioTrackCount} | {notes} | {track}]");
    }
    private CommandResult Status(WireArgs args) {
        if (CommandResult.RequireNoArguments(
            args: args,
            verb: "capture.status"
        ) is { } refusal) {
            return refusal;
        }

        var idleOrigin = (m_source.SourcePath ?? "(baked default)");

        if (m_capture.CurrentSink is not RecordingSession session) {
            return new CommandResult(Output: $"[capture.status: idle | document {idleOrigin} | readback synchronous presenter readback per captured GPU frame while recording | {m_highlights.Describe()}]");
        }

        var status = session.Snapshot();
        var activeOrigin = (m_activeOrigin ?? idleOrigin);
        var clockLabel = FormatClock(clock: (m_activeClock ?? m_source.Document.Clock));
        var fault = ((m_capture.Fault is { } exception)
            ? $" | capture fault {exception.Message}"
            : string.Empty
        );

        return new CommandResult(Output: $"[capture.status: recording -> {status.OutputPath} | codec {status.CodecLanded} | clock {clockLabel} | frames {status.FramesCaptured}/{status.FramesDropped} dropped | audio tracks {status.AudioTrackCount} drops {status.AudioSamplesDropped} | bytes {status.BytesWritten} | document {activeOrigin} | readback synchronous presenter readback per captured GPU frame{fault}]");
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

        var track = FinishCameraTrack(videoPath: session.OutputPath);

        // Snapshot the counters before finalizing (Stop disposes the muxer's stream, which the byte count reads); the
        // final byte size is then taken from the closed file on disk.
        var status = session.Snapshot();

        try {
            session.Stop();
        } finally {
            if (m_lockedByCapture) {
                m_pacing.SetTickLocked(locked: m_lockstepBeforeCapture);
                m_lockedByCapture = false;
            }

            m_activeOrigin = null;
            m_activeClock = null;
        }

        var bytes = TryFileLength(path: session.OutputPath);

        return new CommandResult(Output: $"[capture.stop: wrote {session.OutputPath} | codec {status.CodecLanded} | frames {status.FramesCaptured}/{status.FramesDropped} dropped | audio drops {status.AudioSamplesDropped} | bytes {bytes}{track}]");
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
            description: $"Starts a native recording (Immediate): {CaptureStartForms.Spelling}. It starts from the boot recording document (or the preset or file named by document <config>), applies any output <path> (a file on the World's machine, which only a local principal, the console or a local seat, may name), clock (wall or sim — sim clears audio rows and locks presentation to simulation ticks until capture.stop), and clean (strips audio rows and capture overlays) overrides, resolves the configured video encoder ladder and any authored audio rows against this machine, arms frame capture, arms the presentation observation (world.view.trace) so seat 1's composed camera is kept for every tick presented, and echoes the negotiated codec, active clock, and any declines; an observation a person armed is not taken over, and the echo says the track is skipped. The frames form writes the next <count> presented frames (1 when omitted) as PNG images named <name> under the host's highlight directory, as a world's highlights rows do, and stops by itself.",
            forms: CaptureStartForms,
            handler: (context, args) => Start(principal: context.Principal, args: args)
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "capture.stop",
            description: "Stops the active recording (Immediate): drains and finalizes the container (final cluster, cues, patched duration) and echoes the output path, negotiated codec, frames captured/dropped, audio drops, and byte size, and writes the camera track beside the video as <video path>.camera.json (a puck.presentation.trace.v1 document).",
            handler: (_, args) => Stop(args: args)
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "capture.status",
            description: "Reports the recording state (Immediate): running/idle, the negotiated codec, active clock, frames captured/dropped, audio tracks and drops, bytes written, the output path, and the source document; while idle, the world's highlights rows, the frame runs written and passed over, and where they go.",
            handler: (_, args) => Status(args: args)
        );
    }
}
