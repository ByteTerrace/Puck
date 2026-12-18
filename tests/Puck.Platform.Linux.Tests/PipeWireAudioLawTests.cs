using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.DependencyInjection;
using Puck.Platform.Audio;
using Puck.Platform.Linux.Audio;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux.Tests;

// Audio render on Linux: a PipeWire playback stream behind IAudioRenderDeviceFactory. The format and buffer laws run
// anywhere; the decline law needs libpipewire, and the playback law a running PipeWire server with a sink (on SteamOS,
// the session's own).
[SupportedOSPlatform("linux")]
public sealed class PipeWireAudioLawTests {
    private const int Rate = 48000;
    private const int Quantum = 256;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void LinuxRegistersThePipeWireRenderFactory() {
        Assert.SkipUnless(condition: OperatingSystem.IsLinux(), reason: "the PipeWire factory registers on Linux alone");

        var registration = Assert.Single(collection: new ServiceCollection().AddLinuxAudioRender(), predicate: static descriptor => (descriptor.ServiceType == typeof(IAudioRenderDeviceFactory)));

        Assert.Equal(expected: typeof(PipeWireAudioRenderDeviceFactory), actual: registration.ImplementationType);
    }
    // The words spa_format_audio_raw_build lays for SPA_AUDIO_FORMAT_S16_LE, 2 channels at 48000 Hz positioned FL, FR
    // (spa/include/spa/param/audio/raw-utils.h, PipeWire 1.6): an Object (15) of type Format (0x40003) and id EnumFormat
    // (3), its properties media type audio, subtype raw, format, rate, channels (Id 3 and Int 4 scalars, each padded to
    // 8 bytes) and the positions as an Array (13) of Ids.
    [Fact]
    public void TheFormatParameterIsTheRawAudioObjectPipeWireBuilds() {
        uint[] expected = [
            160, 15, 0x40003, 3,
            1, 0, 4, 3, 1, 0,
            2, 0, 4, 3, 1, 0,
            0x10001, 0, 4, 3, 0x103, 0,
            0x10003, 0, 4, 4, Rate, 0,
            0x10004, 0, 4, 4, 2, 0,
            0x10005, 0, 16, 13, 4, 3, 3, 4,
        ];
        var actual = new uint[(PipeWire.StereoS16FormatBytes / sizeof(uint))];

        PipeWire.WriteStereoS16Format(destination: actual, rate: Rate);

        Assert.Equal(expected: PipeWire.StereoS16FormatBytes, actual: (expected.Length * sizeof(uint)));
        Assert.Equal(actual: actual, expected: expected);
    }
    [Fact]
    public unsafe void ABufferCarriesTheRequestedFramesInQuantaAndAThrowingQuantumRendersSilent() {
        const int Capacity = 1024;
        var samples = ((short*)NativeMemory.Alloc(byteCount: (Capacity * PipeWireAudioRenderDevice.FrameBytes)));

        try {
            var chunk = new PipeWire.SpaChunk();
            var data = new PipeWire.SpaData { Chunk = &chunk, Data = samples, MaxSize = (Capacity * PipeWireAudioRenderDevice.FrameBytes) };
            var spa = new PipeWire.SpaBuffer { DataCount = 1, Datas = &data };
            var buffer = new PipeWire.Buffer { Requested = 600, SpaBuffer = &spa };
            var calls = new List<int>();
            var faults = 0L;

            new Span<short>(length: (2 * Capacity), pointer: samples).Fill(value: -1);

            var frames = PipeWireAudioRenderDevice.FillBuffer(buffer: &buffer, fillFaults: ref faults, maxQuantumFrames: Quantum, fill: span => {
                calls.Add(item: (span.Length / 2));
                span.Fill(value: ((short)calls.Count));

                if (calls.Count == 2) {
                    throw new InvalidOperationException(message: "a world defect");
                }
            });

            Assert.Equal(actual: frames, expected: 600);
            Assert.Equal(actual: calls, expected: [Quantum, Quantum, 88]);
            Assert.Equal(actual: faults, expected: 1L);
            Assert.Equal(expected: 1, actual: samples[0]);
            Assert.Equal(expected: 0, actual: samples[(2 * Quantum)]);
            Assert.Equal(expected: 3, actual: samples[((2 * 600) - 1)]);
            Assert.Equal(expected: -1, actual: samples[(2 * 600)]);
            Assert.Equal(actual: chunk.Offset, expected: 0u);
            Assert.Equal(actual: chunk.Stride, expected: PipeWireAudioRenderDevice.FrameBytes);
            Assert.Equal(actual: chunk.Size, expected: ((uint)(600 * PipeWireAudioRenderDevice.FrameBytes)));

            // A buffer that names no request carries one quantum; one asked for more than it holds carries what it holds.
            buffer.Requested = 0;
            Assert.Equal(expected: Quantum, actual: PipeWireAudioRenderDevice.FillBuffer(buffer: &buffer, fill: static span => span.Clear(), fillFaults: ref faults, maxQuantumFrames: Quantum));
            buffer.Requested = (Capacity + 1);
            Assert.Equal(expected: Capacity, actual: PipeWireAudioRenderDevice.FillBuffer(buffer: &buffer, fill: static span => span.Clear(), fillFaults: ref faults, maxQuantumFrames: Quantum));
            Assert.Equal(actual: chunk.Size, expected: ((uint)(Capacity * PipeWireAudioRenderDevice.FrameBytes)));
        } finally {
            NativeMemory.Free(ptr: samples);
        }
    }
    [Fact]
    public void AnAbsentServerDeclinesWithAReason() {
        Assert.SkipUnless(condition: (OperatingSystem.IsLinux() && PipeWireLibrary.TryInitialize(reason: out _)), reason: "this machine has no libpipewire");

        var factory = new PipeWireAudioRenderDeviceFactory(remote: $"puck-absent-{Guid.NewGuid():N}");
        var device = factory.TryOpen(fill: static span => span.Clear(), maxQuantumFrames: Quantum, reason: out var reason, sampleRate: Rate);

        Assert.Null(@object: device);
        Assert.Contains(actualString: reason, expectedSubstring: "no PipeWire server answered");
    }
    [Fact]
    public async Task TheDefaultSinkPlaysTheStreamInRealTime() {
        Assert.SkipUnless(condition: OperatingSystem.IsLinux(), reason: "PipeWire runs on Linux");

        var fills = 0L;
        var phase = 0.0;
        var device = new PipeWireAudioRenderDeviceFactory().TryOpen(maxQuantumFrames: Quantum, reason: out var reason, sampleRate: Rate, fill: span => {
            // A quiet 440 Hz tone, so a listener at the machine hears the stream play.
            for (var frame = 0; (frame < (span.Length / 2)); frame++) {
                var sample = ((short)(2000 * Math.Sin(a: phase)));

                span[(2 * frame)] = sample;
                span[((2 * frame) + 1)] = sample;
                phase += (((2 * Math.PI) * 440) / Rate);
            }

            _ = Interlocked.Increment(location: ref fills);
        });

        Assert.SkipWhen(condition: (device is null), reason: $"no PipeWire server plays here: {reason}");

        long delivered;
        TimeSpan elapsed;

        using (device) {
            // Let the session manager link the stream and the graph start pulling it.
            for (var wait = 0; ((wait < 40) && (device!.FramesDelivered == 0)); wait++) {
                await Task.Delay(cancellationToken: Token, millisecondsDelay: 50);
            }

            var start = device!.FramesDelivered;
            var clock = Stopwatch.StartNew();

            await Task.Delay(cancellationToken: Token, millisecondsDelay: 1000);
            delivered = (device.FramesDelivered - start);
            elapsed = clock.Elapsed;

            Assert.Null(@object: device.Fault);
            Assert.Equal(expected: 0L, actual: device.FillFaults);
            Assert.True(condition: (device.BufferFrames > 0), userMessage: "The stream holds no buffer.");
        }

        // The sink consumes the stream at its rate: a second of wall clock delivers about a second of frames.
        var expected = (Rate * elapsed.TotalSeconds);

        Assert.True(condition: (Math.Abs(value: (delivered - expected)) < (0.15 * expected)), userMessage: $"{delivered} frames in {elapsed.TotalMilliseconds:0} ms, {Interlocked.Read(location: ref fills)} fills");
    }
    [Fact]
    public void ADisposedStreamLeavesPromptlyAndTheNextOpens() {
        Assert.SkipUnless(condition: OperatingSystem.IsLinux(), reason: "PipeWire runs on Linux");

        var factory = new PipeWireAudioRenderDeviceFactory();
        var first = factory.TryOpen(fill: static span => span.Clear(), maxQuantumFrames: Quantum, reason: out var reason, sampleRate: Rate);

        Assert.SkipWhen(condition: (first is null), reason: $"no PipeWire server plays here: {reason}");

        var clock = Stopwatch.StartNew();

        first!.Dispose();
        first.Dispose();
        Assert.True(condition: (clock.Elapsed < TimeSpan.FromSeconds(value: 1)), userMessage: $"Dispose took {clock.Elapsed.TotalMilliseconds:0} ms.");

        using var second = factory.TryOpen(fill: static span => span.Clear(), maxQuantumFrames: Quantum, reason: out reason, sampleRate: Rate);

        Assert.True(condition: (second is not null), userMessage: reason);
    }
}
