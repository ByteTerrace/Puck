using System.Reflection;
using Microsoft.Extensions.Options;
using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Recording;
using Puck.Abstractions.Windowing;
using Puck.Commands;
using Puck.Hosting;
using Puck.Launcher;
using Puck.Recording.Document;
using Puck.Testing;
using Puck.World.Client;
using Xunit;

namespace Puck.World.Tests;

/// <summary>
/// Laws for native capture configuration defaults, <c>RecordingDocumentLoader.TryLoadFromCommand</c>, and
/// <c>capture.start</c> / <c>capture.status</c> / <c>capture.stop</c> (<see cref="PresentPacingControl.TickLocked"/>,
/// preset/file document loading, <c>clock wall|sim</c>, and <c>clean</c>).
/// </summary>
public sealed class WorldRecordingCommandModuleLawTests {
    private sealed class FakeVideoEncoderFactory : IVideoEncoderFactory {
        private sealed class FakeEncoder(FakeVideoEncoderFactory owner) : IVideoEncoder {
            public string CodecId => "V_MPEG4/ISO/AVC";
            public ReadOnlyMemory<byte> CodecPrivate => ReadOnlyMemory<byte>.Empty;

            public IReadOnlyList<RecordedPacket> Drain() => [];
            public void Dispose() => owner.Disposed = true;
            public IReadOnlyList<RecordedPacket> EncodeFrame(
                ReadOnlySpan<byte> pixels,
                GpuPixelFormat format,
                int width,
                int height,
                long timestampNanoseconds
            ) {
                owner.EncodedFrames.Add(item: (pixels.ToArray(), timestampNanoseconds));

                return [
                    new RecordedPacket(
                        Data: new byte[] { 0x01 },
                        IsKeyframe: true,
                        TimestampNanoseconds: timestampNanoseconds
                    ),
                ];
            }
        }

        public int CreateCalls { get; private set; }
        public bool Disposed { get; private set; }
        public List<(byte[] Pixels, long TimestampNanoseconds)> EncodedFrames { get; } = [];
        public int RequestedBitrateKbps { get; private set; }
        public IReadOnlyList<string>? RequestedCodecLadder { get; private set; }
        public int RequestedFrameRate { get; private set; }
        public bool ShouldDecline { get; set; }

        public IVideoEncoder? Create(
            IReadOnlyList<string> codecLadder,
            int width,
            int height,
            int frameRate,
            int bitrateKilobitsPerSecond,
            out string reason
        ) {
            CreateCalls++;
            RequestedCodecLadder = codecLadder;
            RequestedFrameRate = frameRate;
            RequestedBitrateKbps = bitrateKilobitsPerSecond;

            if (ShouldDecline) {
                reason = "fake video encoder declined";

                return null;
            }

            reason = string.Empty;

            return new FakeEncoder(owner: this);
        }
    }
    private sealed class FakeAudioCaptureSource : IAudioCaptureSource {
        private readonly AutoResetEvent m_dataAvailable = new(initialState: false);

        public int Channels => 2;
        public WaitHandle DataAvailable => m_dataAvailable;
        public long DroppedSampleCount => 0L;
        public int SampleRate => 48000;

        public void Dispose() => m_dataAvailable.Dispose();
        public int Read(Span<float> interleaved, out long firstSampleTimestampNanoseconds) {
            firstSampleTimestampNanoseconds = 0L;

            return 0;
        }
        public void Start() { }
        public void Stop() { }
    }
    private sealed class FakeAudioCaptureSourceFactory : IAudioCaptureSourceFactory {
        public int LoopbackCalls { get; private set; }
        public int MicrophoneCalls { get; private set; }

        public IAudioCaptureSource? CreateLoopback(out string reason) {
            LoopbackCalls++;
            reason = string.Empty;

            return new FakeAudioCaptureSource();
        }
        public IAudioCaptureSource? CreateMicrophone(string? deviceId, out string reason) {
            MicrophoneCalls++;
            reason = string.Empty;

            return new FakeAudioCaptureSource();
        }
        public void ResetCounts() {
            LoopbackCalls = 0;
            MicrophoneCalls = 0;
        }
    }
    private sealed class StaticWindowOptions(NativeWindowOptions value) : IOptions<NativeWindowOptions> {
        public NativeWindowOptions Value => value;
    }
    private sealed class Harness : IDisposable {
        private readonly object m_source;

        public Harness(RecordingDocument? bootDocument = null, string? bootSourcePath = null) {
            Directory = new TemporaryDirectory(prefix: "puck-world-recording-");
            Capture = new FrameCaptureController();
            Clock = new RecordingSessionClock();
            Pacing = new PresentPacingControl(initialTargetHertz: null);
            VideoEncoders = new FakeVideoEncoderFactory();
            AudioSources = new FakeAudioCaptureSourceFactory();

            var assembly = typeof(WorldBootComposition).Assembly;
            var sourceType = assembly.GetType(
                name: "Puck.World.RecordingDocumentSource",
                throwOnError: true
            )!;
            var highlightsType = assembly.GetType(
                name: "Puck.World.WorldHighlightDirector",
                throwOnError: true
            )!;
            var moduleType = assembly.GetType(
                name: "Puck.World.WorldRecordingCommandModule",
                throwOnError: true
            )!;

            var document = (bootDocument ?? RecordingDocument.CreateDefault());

            m_source = sourceType.GetConstructors().Single().Invoke(parameters: [document, bootSourcePath]);

            var client = ClientFixtures.Client(definition: Fixtures.BuildDocument());
            var highlights = highlightsType.GetConstructors().Single().Invoke(parameters: [
                Capture,
                client,
                Directory.PathOf(name: "highlights"),
            ]);
            var module = ((ICommandModule)moduleType.GetConstructors().Single().Invoke(parameters: [
                Capture,
                VideoEncoders,
                AudioSources,
                Clock,
                m_source,
                new StaticWindowOptions(value: new NativeWindowOptions {
                    Height = 4U,
                    Width = 4U,
                }),
                highlights,
                Pacing,
                client,
                new WorldPresentationProbe(),
            ]));

            Registry = new CommandRegistry(modules: [module]);
        }

        public FakeAudioCaptureSourceFactory AudioSources { get; }
        public FrameCaptureController Capture { get; }
        public RecordingSessionClock Clock { get; }
        public TemporaryDirectory Directory { get; }
        public PresentPacingControl Pacing { get; }
        public CommandRegistry Registry { get; }
        public RecordingDocument SourceDocument => ((RecordingDocument)m_source.GetType().GetProperty(name: "Document")!.GetValue(obj: m_source)!);
        public FakeVideoEncoderFactory VideoEncoders { get; }

        public void CaptureCpuFrame(ulong elapsedTicks, byte fill = 0) {
            var pixels = new byte[((4 * 4) * 4)];

            if (fill != 0) {
                Array.Fill(array: pixels, value: fill);
            }

            var context = new FrameContext(
                AccumulatorTicks: 0UL,
                DeltaTicks: 840UL,
                FrameDeltaTicks: 840UL,
                Host: null!,
                StepTicks: 840UL,
                TargetHeight: 4U,
                TargetWidth: 4U,
                ElapsedTicks: elapsedTicks
            );

            Capture.Capture(
                context: in context,
                readback: null,
                surface: Surface.CpuPixels(
                    format: GpuPixelFormat.R8G8B8A8Unorm,
                    height: 4U,
                    pixels: pixels,
                    width: 4U
                )
            );
        }
        public void Dispose() {
            if (Capture.IsArmed) {
                _ = Registry.Submit(line: "capture.stop");
            }

            Capture.Dispose();
            Directory.Dispose();
        }
    }

    private static (bool Loaded, RecordingDocument? Document, string ResolvedOrigin, string Reason) InvokeTryLoadFromCommand(string spec) {
        var loaderType = typeof(WorldBootComposition).Assembly.GetType(
            name: "Puck.World.RecordingDocumentLoader",
            throwOnError: true
        )!;
        var method = loaderType.GetMethod(
            bindingAttr: BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
            name: "TryLoadFromCommand"
        )!;
        var parameters = new object?[] { spec, null, null, null };
        var loaded = ((bool)method.Invoke(
            obj: null,
            parameters: parameters
        )!);

        return (
            loaded,
            ((RecordingDocument?)parameters[1]),
            ((string)parameters[2]!),
            ((string)parameters[3]!)
        );
    }
    private static RecordingDocument LoadShippedDocument(string relativePath) {
        var path = PuckPaths.Shipped(relativePath: relativePath);

        Assert.True(
            condition: File.Exists(path: path),
            userMessage: $"Shipped recording document missing at {path}"
        );

        var loaded = RecordingDocumentSerialization.TryLoad(
            document: out var document,
            reason: out var reason,
            utf8Json: File.ReadAllBytes(path: path)
        );

        Assert.True(condition: loaded, userMessage: reason);
        Assert.NotNull(@object: document);
        RecordingDocumentValidator.Validate(document: document!);

        return document!;
    }

    [Fact]
    public void ShippedDefaultAndShowcaseDocumentsValidateCleanlyWithoutAudioOrOverlays() {
        var defaultDoc = LoadShippedDocument(relativePath: "Assets/recordings/default.recording.json");
        var showcaseDoc = LoadShippedDocument(relativePath: "Assets/recordings/showcase.recording.json");

        Assert.Equal(expected: RecordingClock.Wall, actual: defaultDoc.Clock);
        Assert.Empty(collection: (defaultDoc.Audio ?? []));
        Assert.Empty(collection: (defaultDoc.Overlays ?? []));
        Assert.Equal(expected: ["av1", "h264"], actual: defaultDoc.Video?.CodecLadder);

        Assert.Equal(expected: RecordingClock.Sim, actual: showcaseDoc.Clock);
        Assert.Empty(collection: (showcaseDoc.Audio ?? []));
        Assert.Empty(collection: (showcaseDoc.Overlays ?? []));
        Assert.Equal(expected: ["av1", "h264"], actual: showcaseDoc.Video?.CodecLadder);
        Assert.Equal(expected: 60, actual: showcaseDoc.Video?.FrameRate);
        Assert.Equal(expected: 24000, actual: showcaseDoc.Video?.BitrateKbps);
    }
    [Fact]
    public void BakedDefaultHasNoAudioOrOverlays() {
        var baked = RecordingDocument.CreateDefault();

        RecordingDocumentValidator.Validate(document: baked);
        Assert.Equal(expected: RecordingClock.Wall, actual: baked.Clock);
        Assert.Empty(collection: (baked.Audio ?? []));
        Assert.Empty(collection: (baked.Overlays ?? []));
        Assert.Equal(expected: ["av1", "h264"], actual: baked.Video?.CodecLadder);
    }
    [Fact]
    public void TryLoadFromCommandResolvesPresetsAndExplicitPathsAndRejectsInvalidSpecs() {
        var showcase = InvokeTryLoadFromCommand(spec: "showcase");

        Assert.True(condition: showcase.Loaded, userMessage: showcase.Reason);
        Assert.Equal(
            expected: PuckPaths.Shipped(relativePath: "Assets/recordings/showcase.recording.json"),
            actual: showcase.ResolvedOrigin
        );
        Assert.Equal(expected: RecordingClock.Sim, actual: showcase.Document?.Clock);

        var @default = InvokeTryLoadFromCommand(spec: " default ");

        Assert.True(condition: @default.Loaded, userMessage: @default.Reason);
        Assert.Equal(
            expected: PuckPaths.Shipped(relativePath: "Assets/recordings/default.recording.json"),
            actual: @default.ResolvedOrigin
        );
        Assert.Equal(expected: RecordingClock.Wall, actual: @default.Document?.Clock);

        using var directory = new TemporaryDirectory(prefix: "puck-recording-cmd-load-");
        var customPath = directory.PathOf(name: "custom.recording.json");
        var customDoc = (RecordingDocument.CreateDefault() with {
            Clock = RecordingClock.Sim,
            Video = new RecordingVideo(BitrateKbps: 18000, CodecLadder: ["h264"], FrameRate: 30),
        });

        _ = RecordingDocumentSerialization.Save(document: customDoc, path: customPath);

        var explicitLoaded = InvokeTryLoadFromCommand(spec: customPath);

        Assert.True(condition: explicitLoaded.Loaded, userMessage: explicitLoaded.Reason);
        Assert.Equal(expected: Path.GetFullPath(path: customPath), actual: explicitLoaded.ResolvedOrigin);
        Assert.Equal(expected: 18000, actual: explicitLoaded.Document?.Video?.BitrateKbps);

        var pathWithSeparatorNoJson = directory.PathOf(name: "custom-no-ext");

        _ = RecordingDocumentSerialization.Save(document: customDoc, path: pathWithSeparatorNoJson);

        var explicitNoJsonLoaded = InvokeTryLoadFromCommand(spec: pathWithSeparatorNoJson);

        Assert.True(condition: explicitNoJsonLoaded.Loaded, userMessage: explicitNoJsonLoaded.Reason);
        Assert.Equal(expected: Path.GetFullPath(path: pathWithSeparatorNoJson), actual: explicitNoJsonLoaded.ResolvedOrigin);

        var empty = InvokeTryLoadFromCommand(spec: "   ");

        Assert.False(condition: empty.Loaded);
        Assert.Null(@object: empty.Document);
        Assert.Equal(actual: empty.ResolvedOrigin, expected: string.Empty);

        var missing = InvokeTryLoadFromCommand(spec: "missing-preset");

        Assert.False(condition: missing.Loaded);
        Assert.Null(@object: missing.Document);
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void ClockSimEngagesLockstepDuringCaptureAndStopRestoresPriorState(bool initialTickLocked) {
        using var harness = new Harness();

        harness.Pacing.SetTickLocked(locked: initialTickLocked);

        var output = harness.Directory.PathOf(name: "sim-capture.mkv");
        var start = harness.Registry.Submit(line: $"capture.start {output} clock sim");

        Assert.False(condition: start.IsError, userMessage: start.Output);
        Assert.Contains(expectedSubstring: "clock sim", actualString: start.Output, comparisonType: StringComparison.Ordinal);
        Assert.True(condition: harness.Capture.IsArmed);
        Assert.True(condition: harness.Pacing.TickLocked);

        var status = harness.Registry.Submit(line: "capture.status");

        Assert.False(condition: status.IsError, userMessage: status.Output);
        Assert.Contains(expectedSubstring: "clock sim", actualString: status.Output, comparisonType: StringComparison.Ordinal);
        Assert.Contains(expectedSubstring: "(baked default)", actualString: status.Output, comparisonType: StringComparison.Ordinal);

        harness.CaptureCpuFrame(elapsedTicks: 1000UL);
        harness.CaptureCpuFrame(elapsedTicks: 6040UL);

        var stop = harness.Registry.Submit(line: "capture.stop");

        Assert.False(condition: stop.IsError, userMessage: stop.Output);
        Assert.False(condition: harness.Capture.IsArmed);
        Assert.Equal(expected: initialTickLocked, actual: harness.Pacing.TickLocked);
        Assert.Equal(expected: 2, actual: harness.VideoEncoders.EncodedFrames.Count);
        Assert.Equal(expected: 0L, actual: harness.VideoEncoders.EncodedFrames[0].TimestampNanoseconds);
        // 5040 engine ticks at 50400 ticks/s = 0.1 s = 100_000_000 ns.
        Assert.Equal(expected: 100_000_000L, actual: harness.VideoEncoders.EncodedFrames[1].TimestampNanoseconds);

        var idleStatus = harness.Registry.Submit(line: "capture.status");

        Assert.Contains(expectedSubstring: "idle", actualString: idleStatus.Output, comparisonType: StringComparison.Ordinal);
    }
    [Fact]
    public void DocumentShowcaseLoadsShowcaseConfigAndManagesLockstep() {
        using var harness = new Harness();

        Assert.False(condition: harness.Pacing.TickLocked);

        var showcaseOutput = harness.Directory.PathOf(name: "showcase.mkv");
        var start = harness.Registry.Submit(line: $"capture.start {showcaseOutput} document showcase");

        Assert.False(condition: start.IsError, userMessage: start.Output);
        Assert.Contains(expectedSubstring: "clock sim", actualString: start.Output, comparisonType: StringComparison.Ordinal);
        Assert.True(condition: harness.Pacing.TickLocked);
        Assert.Equal(expected: ["av1", "h264"], actual: harness.VideoEncoders.RequestedCodecLadder);
        Assert.Equal(expected: 60, actual: harness.VideoEncoders.RequestedFrameRate);
        Assert.Equal(expected: 24000, actual: harness.VideoEncoders.RequestedBitrateKbps);
        Assert.Equal(expected: 0, actual: harness.AudioSources.MicrophoneCalls);
        Assert.Equal(expected: 0, actual: harness.AudioSources.LoopbackCalls);

        var status = harness.Registry.Submit(line: "capture.status");

        Assert.Contains(expectedSubstring: "clock sim", actualString: status.Output, comparisonType: StringComparison.Ordinal);
        Assert.Contains(
            expectedSubstring: PuckPaths.Shipped(relativePath: "Assets/recordings/showcase.recording.json"),
            actualString: status.Output,
            comparisonType: StringComparison.Ordinal
        );

        var stop = harness.Registry.Submit(line: "capture.stop");

        Assert.False(condition: stop.IsError, userMessage: stop.Output);
        Assert.False(condition: harness.Pacing.TickLocked);
        Assert.True(condition: harness.VideoEncoders.Disposed);

        var wallOverrideOutput = harness.Directory.PathOf(name: "showcase-wall.mkv");
        var wallStart = harness.Registry.Submit(line: $"capture.start {wallOverrideOutput} document showcase clock wall");

        Assert.False(condition: wallStart.IsError, userMessage: wallStart.Output);
        Assert.Contains(expectedSubstring: "clock wall", actualString: wallStart.Output, comparisonType: StringComparison.Ordinal);
        Assert.False(condition: harness.Pacing.TickLocked);

        var wallStop = harness.Registry.Submit(line: "capture.stop");

        Assert.False(condition: wallStop.IsError, userMessage: wallStop.Output);
        Assert.False(condition: harness.Pacing.TickLocked);
    }
    [Fact]
    public void CleanStripsAudioAndOverlaysWithoutMutatingSourceDocument() {
        var noisyDocument = new RecordingDocument(
            Audio: [
                new RecordingAudioRow(Id: "mic", Kind: RecordingAudioKind.Microphone),
                new RecordingAudioRow(Id: "loop", Kind: RecordingAudioKind.Loopback),
            ],
            Clock: RecordingClock.Wall,
            Overlays: [
                new OverlayRow(
                    Color: "#FFFFFFFF",
                    Height: 1.0f,
                    Kind: OverlayKind.Rect,
                    Width: 1.0f,
                    X: 0.0f,
                    Y: 0.0f
                ),
            ],
            Video: new RecordingVideo(CodecLadder: ["h264"])
        );

        using var harness = new Harness(bootDocument: noisyDocument, bootSourcePath: "noisy.recording.json");

        // Control: without clean, audio sources open and the white overlay paints onto zeroed frames.
        var baselineOut = harness.Directory.PathOf(name: "noisy.mkv");
        var baselineStart = harness.Registry.Submit(line: $"capture.start {baselineOut}");

        Assert.False(condition: baselineStart.IsError, userMessage: baselineStart.Output);
        Assert.Contains(expectedSubstring: "clock wall", actualString: baselineStart.Output, comparisonType: StringComparison.Ordinal);
        Assert.Equal(expected: 1, actual: harness.AudioSources.MicrophoneCalls);
        Assert.Equal(expected: 1, actual: harness.AudioSources.LoopbackCalls);
        harness.CaptureCpuFrame(elapsedTicks: 0UL);
        Assert.False(condition: harness.Registry.Submit(line: "capture.stop").IsError);
        Assert.Equal(expected: ((byte)255), actual: harness.VideoEncoders.EncodedFrames[0].Pixels[0]);

        harness.AudioSources.ResetCounts();
        harness.VideoEncoders.EncodedFrames.Clear();

        var cleanOut = harness.Directory.PathOf(name: "clean.mkv");
        var cleanStart = harness.Registry.Submit(line: $"capture.start {cleanOut} clean");

        Assert.False(condition: cleanStart.IsError, userMessage: cleanStart.Output);
        Assert.Contains(expectedSubstring: "clock wall", actualString: cleanStart.Output, comparisonType: StringComparison.Ordinal);
        Assert.Contains(expectedSubstring: "audio tracks 0", actualString: cleanStart.Output, comparisonType: StringComparison.Ordinal);
        Assert.Equal(expected: 0, actual: harness.AudioSources.MicrophoneCalls);
        Assert.Equal(expected: 0, actual: harness.AudioSources.LoopbackCalls);
        harness.CaptureCpuFrame(elapsedTicks: 0UL);
        Assert.False(condition: harness.Registry.Submit(line: "capture.stop").IsError);
        Assert.Equal(expected: ((byte)0), actual: harness.VideoEncoders.EncodedFrames[0].Pixels[0]);

        Assert.Equal(expected: 2, actual: harness.SourceDocument.Audio?.Count);
        Assert.Single(collection: harness.SourceDocument.Overlays!);

        // Overriding to clock sim clears inherited audio rows instead of failing validation.
        var simOut = harness.Directory.PathOf(name: "sim-over-noisy.mkv");
        var simStart = harness.Registry.Submit(line: $"capture.start {simOut} clock sim");

        Assert.False(condition: simStart.IsError, userMessage: simStart.Output);
        Assert.Contains(expectedSubstring: "clock sim", actualString: simStart.Output, comparisonType: StringComparison.Ordinal);
        Assert.Equal(expected: 0, actual: harness.AudioSources.MicrophoneCalls);
        Assert.Equal(expected: 0, actual: harness.AudioSources.LoopbackCalls);
        Assert.True(condition: harness.Pacing.TickLocked);
        Assert.False(condition: harness.Registry.Submit(line: "capture.stop").IsError);
        Assert.False(condition: harness.Pacing.TickLocked);
    }
    [Fact]
    public void InvalidInvocationsRefuseCleanlyWithoutChangingPacingOrArmingCapture() {
        using var harness = new Harness();
        var badJsonPath = harness.Directory.WriteText(name: "bad.recording.json", text: "{ not json");

        foreach (var line in ((string[])[
            "capture.start clock bogus",
            "capture.start clock Sim",
            "capture.start clock",
            "capture.start document",
            "capture.start document \"   \"",
            "capture.start \"   \"",
            "capture.start first.mkv second.mkv",
            "capture.start clean clean",
            "capture.start clock wall clock sim",
            "capture.start document showcase document default",
            "capture.start frames",
            "capture.start frames bad!name",
            "capture.start frames shot 0",
        ])) {
            var result = harness.Registry.Submit(line: line);

            Assert.True(condition: result.IsError, userMessage: $"Expected error for '{line}', got '{result.Output}'");
            Assert.False(condition: harness.Capture.IsArmed, userMessage: $"Capture armed unexpectedly for '{line}'");
            Assert.False(condition: harness.Pacing.TickLocked, userMessage: $"TickLocked altered unexpectedly for '{line}'");
        }

        foreach (var line in ((string[])[
            "capture.start document does-not-exist",
            $"capture.start out.mkv document {badJsonPath}",
        ])) {
            var result = harness.Registry.Submit(line: line);

            Assert.True(condition: result.IsError, userMessage: $"Expected error for '{line}', got '{result.Output}'");
            Assert.Contains(expectedSubstring: "declined", actualString: result.Output, comparisonType: StringComparison.Ordinal);
            Assert.False(condition: harness.Capture.IsArmed);
            Assert.False(condition: harness.Pacing.TickLocked);
        }

        Assert.Equal(expected: 0, actual: harness.VideoEncoders.CreateCalls);
        Assert.Equal(expected: 0, actual: harness.AudioSources.MicrophoneCalls);
        Assert.Equal(expected: 0, actual: harness.AudioSources.LoopbackCalls);

        // Declining encoder creation leaves lockstep untouched too.
        harness.VideoEncoders.ShouldDecline = true;

        var declined = harness.Registry.Submit(line: $"capture.start {harness.Directory.PathOf(name: "declined.mkv")} clock sim");

        Assert.True(condition: declined.IsError);
        Assert.Contains(expectedSubstring: "declined", actualString: declined.Output, comparisonType: StringComparison.Ordinal);
        Assert.False(condition: harness.Capture.IsArmed);
        Assert.False(condition: harness.Pacing.TickLocked);

        // Already-armed refusal preserves the active capture and lockstep state.
        harness.VideoEncoders.ShouldDecline = false;

        var validOut = harness.Directory.PathOf(name: "active.mkv");

        Assert.False(condition: harness.Registry.Submit(line: $"capture.start {validOut} clock sim").IsError);
        Assert.True(condition: harness.Pacing.TickLocked);

        var secondStart = harness.Registry.Submit(line: $"capture.start {harness.Directory.PathOf(name: "second.mkv")}");

        Assert.True(condition: secondStart.IsError);
        Assert.Contains(expectedSubstring: "already recording", actualString: secondStart.Output, comparisonType: StringComparison.Ordinal);
        Assert.True(condition: harness.Capture.IsArmed);
        Assert.True(condition: harness.Pacing.TickLocked);

        Assert.False(condition: harness.Registry.Submit(line: "capture.stop").IsError);
        Assert.False(condition: harness.Pacing.TickLocked);
    }
}
