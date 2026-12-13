using Puck.Abstractions.Capture;
using Puck.Abstractions.Recording;
using Puck.Abstractions.Waiting;
using Puck.Recording.Audio;
using Puck.Recording.Document;
using Puck.Recording.Matroska;
using Puck.Recording.Overlay;

namespace Puck.Recording.Session;

/// <summary>
/// The recording graph's session: implements the engine's <see cref="ICaptureSink"/> frame tap and drives the whole
/// pipeline — a copy-and-enqueue on the render thread, one encode thread, and one audio thread.
/// </summary>
/// <remarks>
/// The encode thread composites overlays, encodes video, and writes to the muxer, in that order; the audio thread
/// drains, mixes, encodes to Opus, and writes to the muxer, in that order. All muxer calls are serialized through
/// one lock; the render thread never blocks (a full queue drops the newest frame and counts it). Every buffer is
/// rented at start-up, so steady state does not allocate.
/// <para>
/// Build one through <see cref="TryCreate"/>: it resolves the document's codec ladder and audio rows against the
/// supplied platform factories, opening only what this machine can encode and capture, and reports a loud reason
/// when the ladder or a device declines. Arm the host's frame-capture controller with the returned sink; call
/// <see cref="Stop"/> (or dispose) to finalize the container.
/// </para>
/// </remarks>
public sealed class RecordingSession : ICaptureSink, IAudioPacketSink {
    private const int AudioBitrateBitsPerSecond = 160_000;
    private const long EngineTicksPerSecond = 50_400L;
    private const long NanosecondsPerSecond = 1_000_000_000L;

    private static readonly WaitReason AudioReason = new(Subsystem: "recording", WaitsFor: "the muxer to start or a source's samples");
    private static readonly WaitReason EncodeReason = new(Subsystem: "recording", WaitsFor: "a captured frame to encode");
    private static readonly WaitReason StopReason = new(Subsystem: "recording", WaitsFor: "a recording session's thread to finish");

    private readonly OpusAudioLane? m_audioLane;
    private readonly Thread? m_audioThread;
    private readonly RecordingClock m_clock;
    private readonly OverlayCompositor m_compositor;
    private readonly Thread? m_encodeThread;
    private readonly FrameSlotQueue? m_frameQueue;
    private readonly MatroskaMuxer m_muxer;
    private readonly FileStream m_output;
    private readonly RecordingSessionClock m_sessionClock;
    private readonly bool m_stripAv1Td;
    private readonly IVideoEncoder? m_videoEncoder;
    private readonly int m_videoHeight;
    private readonly int m_videoWidth;

    private bool m_disposed;
    private long m_firstTick;
    private long m_framesCaptured;
    private long m_framesDropped;
    private bool m_haveFirstTick;
    private volatile bool m_muxerStarted;
    private bool m_videoTrackRegistered;

    private (long SessionNanoseconds, long SimNanoseconds) ComputeTimestamps(in CaptureFrame frame) {
        // The same clock the audio sources stamp against, so video and audio share one epoch and one exact rescale.
        var sessionNs = m_sessionClock.NowNanoseconds();

        if (!m_haveFirstTick) {
            m_haveFirstTick = true;
            m_firstTick = ((long)frame.TimestampTicks);
        }

        var tickDelta = (((long)frame.TimestampTicks) - m_firstTick);
        var simNs = ((tickDelta * NanosecondsPerSecond) / EngineTicksPerSecond);

        return (sessionNs, simNs);
    }
    private void ProcessSlot(FrameSlotQueue.Slot slot) {
        var pixels = slot.Pixels.AsSpan(
            start: 0,
            length: slot.Length
        );

        if (m_compositor.HasOverlays) {
            m_compositor.Composite(
                format: slot.Format,
                height: slot.Height,
                pixels: pixels,
                sessionTimeNanoseconds: slot.SessionTimeNanoseconds,
                simTimeNanoseconds: slot.SimTimeNanoseconds,
                width: slot.Width
            );
        }

        var packets = m_videoEncoder!.EncodeFrame(
            format: slot.Format,
            height: slot.Height,
            pixels: pixels,
            timestampNanoseconds: slot.TimestampNanoseconds,
            width: slot.Width
        );

        lock (m_muxSync) {
            foreach (var packet in packets) {
                if (!m_videoTrackRegistered) {
                    RegisterVideoTrack();
                }

                WriteVideoBlock(packet: packet);
            }
        }

        _ = Interlocked.Increment(location: ref m_framesCaptured);
    }
    private void RegisterVideoTrack() {
        m_videoTrackNumber = m_muxer.AddVideoTrack(
            codecId: m_videoEncoder!.CodecId,
            codecPrivate: m_videoEncoder.CodecPrivate,
            height: m_videoHeight,
            width: m_videoWidth
        );
        m_muxer.Start();
        m_videoTrackRegistered = true;
        MarkMuxerStarted();
    }
    private static OpusAudioLane? ResolveAudioLane(RecordingSessionOptions options, List<string> notes) {
        if (
            (options.AudioSourceFactory is null) ||
            (options.Document.Audio is not { Count: > 0 } rows)
        ) {
            return null;
        }

        var bindings = new List<AudioLaneSource>();

        foreach (var row in rows) {
            var source = ((row.Kind == RecordingAudioKind.Loopback)
                ? options.AudioSourceFactory.CreateLoopback(reason: out var reason)
                : options.AudioSourceFactory.CreateMicrophone(
                    deviceId: row.Device,
                    reason: out reason
                )
            );

            if (source is null) {
                notes.Add(item: $"audio '{row.Id}' declined ({reason})");

                continue;
            }

            bindings.Add(item: new AudioLaneSource(
                Gain: row.Gain,
                Isolated: (row.Track == RecordingAudioTrackMode.Isolated),
                Source: source
            ));
        }

        return ((bindings.Count == 0)
            ? null
            : new OpusAudioLane(
                bitrateBitsPerSecond: AudioBitrateBitsPerSecond,
                sources: bindings
            )
        );
    }
    private static string ResolveOutputPath(RecordingSessionOptions options, bool hasVideo, bool webm) {
        if (options.Document.Output is not null) {
            return options.Document.Output!;
        }

        var extension = ((hasVideo && webm)
            ? ".webm"
            : ".mkv"
        );

        return Path.Combine(
            path1: options.OutputDirectory,
            path2: (options.FileNamePrefix + extension)
        );
    }
    // The video track's extent: the document's own size, else the source's, trimmed to even because the encoders take
    // NV12. Frames keep the source's extent; the encoder crops or fits them into this one.
    private static (int Width, int Height) TrackExtent(RecordingSessionOptions options) => (
        ((options.Document.Video?.Width ?? options.SourceWidth) & ~1),
        ((options.Document.Video?.Height ?? options.SourceHeight) & ~1)
    );
    private static IVideoEncoder? ResolveVideoEncoder(RecordingSessionOptions options, List<string> notes) {
        if (
            (options.VideoEncoderFactory is null) ||
            (options.Document.Video is not { } video)
        ) {
            return null;
        }

        var (width, height) = TrackExtent(options: options);
        var encoder = options.VideoEncoderFactory.Create(
            bitrateKilobitsPerSecond: video.BitrateKbps,
            codecLadder: (video.CodecLadder ?? ["av1", "h264"]),
            frameRate: video.FrameRate,
            height: height,
            reason: out var reason,
            width: width
        );

        if (encoder is null) {
            notes.Add(item: $"video declined ({reason})");
        }

        return encoder;
    }
    // Sleeps until the muxer has started (or the session stops), then pumps whenever a source has written samples.
    private void RunAudio() {
        // The audio thread is the lane's consumer: it idles until the muxer starts or the session stops, then on its
        // sources' samples.
        var consumer = HostWaits.ClaimConsumer(reason: in AudioReason);

        _ = HostWaits.IdleAny(consumer: consumer, handles: [m_stopSignal, m_muxerReady], timeout: Timeout.InfiniteTimeSpan);

        if (!m_muxerStarted) {
            return;
        }

        while (m_running) {
            m_audioLane!.Pump(sink: this);

            if (!m_audioLane.WaitForSamples(cancel: m_stopSignal, consumer: consumer)) {
                break;
            }
        }

        m_audioLane!.Flush(sink: this);
    }
    private void MarkMuxerStarted() {
        m_muxerStarted = true;
        _ = m_muxerReady.Set();
    }
    private void RunEncode() {
        // The encode thread is the frame queue's consumer.
        var consumer = HostWaits.ClaimConsumer(reason: in EncodeReason);

        while (true) {
            var slot = m_frameQueue!.TryTake();

            if (slot is not null) {
                ProcessSlot(slot: slot);
                m_frameQueue.Release();

                continue;
            }

            if (!m_running) {
                break;
            }

            // Consume sets the event after publishing a slot and Stop sets it after clearing m_running, so a wake is
            // never lost between the take above and this wait.
            _ = HostWaits.Idle(consumer: consumer, handle: m_frameAvailable, timeout: Timeout.InfiniteTimeSpan);
        }

        lock (m_muxSync) {
            if (m_videoTrackRegistered) {
                foreach (var packet in m_videoEncoder!.Drain()) {
                    WriteVideoBlock(packet: packet);
                }
            }
        }
    }
    private static bool TryOpenOutput(
        RecordingSessionOptions options,
        bool hasVideo,
        bool webm,
        out string outputPath,
        out FileStream output,
        out string reason
    ) {
        outputPath = string.Empty;
        output = null!;

        if (
            (options.Document.Output is not null) &&
            string.IsNullOrWhiteSpace(value: options.Document.Output)
        ) {
            reason = "output path is empty or whitespace.";

            return false;
        }

        var candidate = options.Document.Output;

        try {
            candidate ??= ResolveOutputPath(
                hasVideo: hasVideo,
                options: options,
                webm: webm
            );
            outputPath = Path.GetFullPath(path: candidate);
            _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: outputPath)!);
            output = new FileStream(
                access: FileAccess.ReadWrite,
                mode: FileMode.Create,
                path: outputPath,
                share: FileShare.Read
            );
            reason = string.Empty;

            return true;
        } catch (Exception exception) when (
            ((exception is ArgumentException)
            || (exception is IOException)
            || (exception is NotSupportedException)
            || (exception is UnauthorizedAccessException)
            || (exception is System.Security.SecurityException))
        ) {
            var displayPath = (candidate ?? $"directory '{(options.OutputDirectory ?? "(null)")}', prefix '{(options.FileNamePrefix ?? "(null)")}'");

            reason = $"output path '{displayPath.Replace(
                comparisonType: StringComparison.Ordinal,
                newValue: "\\0",
                oldValue: "\0"
            )}' is unusable: {exception.Message.ReplaceLineEndings(replacementText: " ")}";

            return false;
        }
    }
    // Writes one video packet, stripping AV1 temporal-delimiter OBUs first (H.264 passes through). Called only on the
    // encode thread under m_muxSync, so the reused scratch buffer needs no synchronization of its own.
    private void WriteVideoBlock(RecordedPacket packet) {
        var data = packet.Data.Span;

        if (m_stripAv1Td) {
            var stripped = Av1TemporalDelimiterFilter.Strip(
                destination: ref m_av1Scratch,
                temporalUnit: data
            );

            if (stripped >= 0) {
                data = m_av1Scratch.AsSpan(
                    length: stripped,
                    start: 0
                );
            }
        }

        m_muxer.WriteBlock(
            data: data,
            isKeyframe: packet.IsKeyframe,
            timestampNanoseconds: packet.TimestampNanoseconds,
            trackNumber: m_videoTrackNumber
        );
    }

    /// <inheritdoc/>
    public void Consume(in CaptureFrame frame) {
        if (
            !m_running ||
            (m_frameQueue is null)
        ) {
            return;
        }

        var surface = frame.Surface;

        if (!surface.IsCpuPixels) {
            return;
        }

        var pixels = surface.Pixels.Span;
        var slot = m_frameQueue.TryAcquire();

        if (
            (slot is null) ||
            (pixels.Length > slot.Pixels.Length)
        ) {
            _ = Interlocked.Increment(location: ref m_framesDropped);

            return;
        }

        var (sessionNs, simNs) = ComputeTimestamps(frame: in frame);

        pixels.CopyTo(destination: slot.Pixels);
        slot.Format = surface.Format;
        slot.Height = ((int)surface.Height);
        slot.Length = pixels.Length;
        slot.SessionTimeNanoseconds = sessionNs;
        slot.SimTimeNanoseconds = simNs;
        slot.TimestampNanoseconds = ((m_clock == RecordingClock.Sim)
            ? simNs
            : sessionNs
        );
        slot.Width = ((int)surface.Width);
        m_frameQueue.Publish();
        _ = m_frameAvailable.Set();
    }
    /// <inheritdoc/>
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        Stop();
        m_disposed = true;
    }
    /// <summary>Takes an honest snapshot of the session's progress for a status echo.</summary>
    /// <returns>The current counters.</returns>
    public RecordingStatus Snapshot() {
        long bytesWritten;

        lock (m_muxSync) {
            bytesWritten = m_muxer.BytesWritten;
        }

        return new RecordingStatus(
            AudioSamplesDropped: (m_audioLane?.DroppedSampleCount ?? 0L),
            AudioTrackCount: (m_audioLane?.Encoders.Count ?? 0),
            BytesWritten: bytesWritten,
            CodecLanded: CodecLanded,
            FramesCaptured: Interlocked.Read(location: ref m_framesCaptured),
            FramesDropped: Interlocked.Read(location: ref m_framesDropped),
            OutputPath: OutputPath,
            VideoEnabled: (m_videoEncoder is not null)
        );
    }
    /// <summary>Stops capture, finalizes the container (final cluster, cues, patched duration), and releases resources.</summary>
    public void Stop() {
        if (!m_running) {
            return;
        }

        m_running = false;
        _ = m_frameAvailable.Set();
        _ = m_stopSignal.Set();
        // Both threads, told to stop, leave once their last frame and samples are muxed: their joins settle through the
        // door.
        if (m_encodeThread is { } encode) { HostWaits.Settle(reason: in StopReason, source: "Puck.Recording", thread: encode); }
        if (m_audioThread is { } audio) { HostWaits.Settle(reason: in StopReason, source: "Puck.Recording", thread: audio); }
        m_audioLane?.Stop();

        lock (m_muxSync) {
            m_muxer.Stop();
        }

        m_muxer.Dispose();
        m_output.Dispose();
        m_videoEncoder?.Dispose();
        m_audioLane?.Dispose();
        m_frameAvailable.Dispose();
        m_muxerReady.Dispose();
        m_stopSignal.Dispose();
    }
    /// <summary>Attempts to create a recording session for a document against the platform's capture factories.</summary>
    /// <param name="options">The document, factories, and source resolution.</param>
    /// <param name="session">The created session on success; otherwise <see langword="null"/>.</param>
    /// <param name="reason">A human-readable note on what landed and what declined (empty on a clean full-fat start).</param>
    /// <returns><see langword="true"/> when at least one lane (video or audio) is recording.</returns>
    public static bool TryCreate(RecordingSessionOptions options, out RecordingSession? session, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: options);

        session = null;

        if (!RecordingDocumentValidator.TryValidate(
            document: options.Document,
            reason: out reason
        )) {
            return false;
        }

        var notes = new List<string>();
        var document = options.Document;
        var videoEncoder = ResolveVideoEncoder(
            notes: notes,
            options: options
        );
        var audioLane = ResolveAudioLane(
            notes: notes,
            options: options
        );

        if (
            (videoEncoder is null) &&
            (audioLane is null)
        ) {
            reason = $"nothing to record: {string.Join(
                separator: "; ",
                values: notes
            )}";

            return false;
        }

        var docTypeWebm = ((videoEncoder is not null) && string.Equals(
            a: videoEncoder.CodecId,
            b: "V_AV1",
            comparisonType: StringComparison.Ordinal
        ));

        if (!TryOpenOutput(
            hasVideo: (videoEncoder is not null),
            options: options,
            output: out var output,
            outputPath: out var outputPath,
            reason: out reason,
            webm: docTypeWebm
        )) {
            videoEncoder?.Dispose();
            audioLane?.Dispose();

            return false;
        }

        var muxer = new MatroskaMuxer(
            output: output,
            webmDocType: docTypeWebm
        );

        if (audioLane is not null) {
            foreach (var encoder in audioLane.Encoders) {
                encoder.TrackNumber = muxer.AddAudioTrack(
                    channelCount: 2,
                    codecDelayNanoseconds: encoder.CodecDelayNanoseconds,
                    codecId: "A_OPUS",
                    codecPrivate: encoder.CodecPrivate,
                    samplingFrequency: 48000.0,
                    seekPreRollNanoseconds: OpusAudioLane.SeekPreRoll
                );
            }
        }

        session = new RecordingSession(
            audioLane: audioLane,
            codecLanded: (videoEncoder?.CodecId ?? "(audio only)"),
            document: document,
            muxer: muxer,
            options: options,
            output: output,
            outputPath: outputPath,
            videoEncoder: videoEncoder
        );
        reason = string.Join(
            separator: "; ",
            values: notes
        );

        return true;
    }
    /// <inheritdoc/>
    public void WriteAudioPacket(int trackNumber, ReadOnlySpan<byte> data, long timestampNanoseconds) {
        lock (m_muxSync) {
            m_muxer.WriteBlock(
                data: data,
                isKeyframe: true,
                timestampNanoseconds: timestampNanoseconds,
                trackNumber: trackNumber
            );
        }
    }

    private byte[] m_av1Scratch = [];
    private readonly AutoResetEvent m_frameAvailable = new(initialState: false);
    private readonly ManualResetEvent m_muxerReady = new(initialState: false);
    private readonly Lock m_muxSync = new();
    private readonly ManualResetEvent m_stopSignal = new(initialState: false);
    private volatile bool m_running = true;
    private int m_videoTrackNumber = -1;

    /// <summary>Gets the codec id that landed for the video lane (or an audio-only marker).</summary>
    public string CodecLanded { get; }
    /// <summary>Gets the resolved output file path.</summary>
    public string OutputPath { get; }

    [OffPool(reason: OffPoolReason.DedicatedThread)]
    private RecordingSession(
        OpusAudioLane? audioLane,
        string codecLanded,
        RecordingDocument document,
        MatroskaMuxer muxer,
        RecordingSessionOptions options,
        FileStream output,
        string outputPath,
        IVideoEncoder? videoEncoder
    ) {
        m_audioLane = audioLane;
        m_clock = document.Clock;
        m_compositor = new OverlayCompositor(overlays: (document.Overlays ?? []));
        m_muxer = muxer;
        m_sessionClock = options.Clock;
        m_output = output;
        m_videoEncoder = videoEncoder;
        // The MF AV1 MFT emits a leading temporal-delimiter OBU per frame; strip it from the block payload for a
        // clean AV1-in-WebM stream (see Av1TemporalDelimiterFilter). H.264 payloads pass through untouched.
        m_stripAv1Td = ((videoEncoder is not null) && string.Equals(
            a: videoEncoder.CodecId,
            b: "V_AV1",
            comparisonType: StringComparison.Ordinal
        ));
        (m_videoWidth, m_videoHeight) = TrackExtent(options: options);
        CodecLanded = codecLanded;
        OutputPath = outputPath;

        if (videoEncoder is not null) {
            m_frameQueue = new FrameSlotQueue(
                capacity: options.EncodeQueueCapacity,
                slotBytes: checked(((options.SourceWidth * options.SourceHeight) * 4))
            );
        } else {
            // Audio only: no frames arrive, so the muxer can start immediately (the OpusHead is already known).
            m_muxer.Start();
            MarkMuxerStarted();
        }

        if (audioLane is not null) {
            m_audioThread = new Thread(start: RunAudio) {
                IsBackground = true,
                Name = "puck-recording-audio",
            };
        }

        if (videoEncoder is not null) {
            m_encodeThread = new Thread(start: RunEncode) {
                IsBackground = true,
                Name = "puck-recording-encode",
            };
        }

        audioLane?.Start();
        m_audioThread?.Start();
        m_encodeThread?.Start();
    }
}
