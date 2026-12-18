using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Windowing;
using Puck.Hosting;
using Puck.Input;
using Xunit;

namespace Puck.Launcher.Tests;

/// <summary>Laws for <see cref="HostWaitScreen"/>, the window's wait screen: it shows as the window opens and says what the
/// root waits for, gives the display to the root's first image, comes back when that image stands still past the grace,
/// moves while it waits, fills its bar with known progress, says a refused root stopped, and reads nothing while the root's
/// frames show. The Deck's first run sat minutes at a blank window before its world's first image.</summary>
public sealed class HostWaitScreenLawTests {
    private const uint Height = 400U;
    private const uint Width = 640U;

    private static readonly Surface Image = Surface.SameDeviceImage(format: GpuPixelFormat.R8G8B8A8Unorm, height: Height, imageHandle: 11, imageViewHandle: 12, width: Width);
    private static readonly Surface OtherImage = Surface.SameDeviceImage(format: GpuPixelFormat.R8G8B8A8Unorm, height: Height, imageHandle: 21, imageViewHandle: 22, width: Width);

    // A clock a law moves by hand, in microseconds.
    private sealed class ManualClock : TimeProvider {
        public long Now { get; private set; } = 5_000_000L;
        public override long TimestampFrequency => 1_000_000L;

        public override long GetTimestamp() => Now;
        public void Advance(double seconds) => Now += ((long)(seconds * TimestampFrequency));
    }
    private sealed class WaitingRoot(HostWait wait) : IRenderRoot {
        public int Describes { get; private set; }
        public HostWait Wait { get; set; } = wait;

        public HostWait DescribeWait() {
            Describes++;

            return Wait;
        }
        public void Dispose() { }
        public RootFrame ProduceFrame(in FrameContext context) => default;
    }

    private static RootFrame Frame(Surface surface, FrameCompletion completion) => new(Render: new FrameRender(Completion: completion, Reason: ((completion == FrameCompletion.Rendered) ? null : "a law's wait")), Surface: surface);
    private static (HostWaitScreen Screen, ManualClock Clock, StringWriter Lines) Make() {
        var clock = new ManualClock();
        var lines = new StringWriter();

        return (new HostWaitScreen(processStart: (clock.Now - 37_000_000L), time: clock, writer: lines), clock, lines);
    }
    private static async Task<(HostWaitScreen Screen, ManualClock Clock, StringWriter Lines)> MakeWithGlyphs() {
        Assert.NotNull(@object: await HostWaitGlyphs.Prepare());

        return Make();
    }
    private static Surface Accept(HostWaitScreen screen, Surface surface) {
        if (!surface.IsEmpty) { screen.Presented(surface: surface); }
        return surface;
    }
    private static ReadOnlySpan<uint> Words(Surface surface) => MemoryMarshal.Cast<byte, uint>(span: surface.Pixels.Span);
    // The pixels of a band of rows, as fractions of the height, that differ from the screen's background (its first word).
    private static int Marked(Surface surface, float from, float to) {
        var words = Words(surface: surface);
        var background = words[0];
        var marked = 0;

        for (var y = ((int)(from * surface.Height)); (y < ((int)(to * surface.Height))); y++) {
            foreach (var word in words.Slice(start: (y * ((int)surface.Width)), length: ((int)surface.Width))) {
                marked += ((word != background) ? 1 : 0);
            }
        }

        return marked;
    }

    [Fact]
    public async Task TheScreenShowsAsTheWindowOpensAndSaysWhatTheRootWaitsFor() {
        var (screen, _, lines) = await MakeWithGlyphs();
        var root = new WaitingRoot(wait: new HostWait(Activity: "Preparing shaders for this device", Done: 3, FirstStartWork: true, Total: 71));
        var opened = screen.Open(height: Height, openedAt: 5_000_000L, root: root, width: Width);

        Assert.False(condition: screen.IsShowing);
        Assert.Empty(collection: lines.ToString());
        screen.Presented(surface: opened);
        Assert.True(condition: opened.IsCpuPixels);
        Assert.Equal(expected: (Width, Height), actual: (opened.Width, opened.Height));
        Assert.True(condition: screen.IsShowing);
        Assert.Equal(expected: 1, actual: root.Describes);
        // The name, the activity, the count and clock, and the first start's note each draw in their bands.
        Assert.True(condition: (Marked(from: 0.30f, surface: opened, to: 0.44f) > 200));
        Assert.True(condition: (Marked(from: 0.48f, surface: opened, to: 0.54f) > 200));
        Assert.True(condition: (Marked(from: 0.61f, surface: opened, to: 0.66f) > 50));
        Assert.True(condition: (Marked(from: 0.68f, surface: opened, to: 0.73f) > 50));
        Assert.Contains(expectedSubstring: "[run: wait screen shown 37.00 s after the start, 0.00 s after the window opened", actualString: lines.ToString());
        Assert.Contains(expectedSubstring: "[host.wait] Preparing shaders for this device (at 37.00 s)", actualString: lines.ToString());
    }
    [Fact]
    public void TheRootsFirstImageReplacesTheScreen() {
        var (screen, clock, lines) = Make();
        var root = new WaitingRoot(wait: HostWait.Loading);

        screen.Presented(surface: screen.Open(height: Height, openedAt: 5_000_000L, root: root, width: Width));
        clock.Advance(seconds: 0.5);
        Assert.True(condition: Accept(screen: screen, surface: screen.Choose(height: Height, produced: Frame(completion: FrameCompletion.NotYetRenderable, surface: default), root: root, width: Width)).IsCpuPixels);
        clock.Advance(seconds: 40);

        // Choosing the image does not draw the world; the presenter accepting it does.
        var shown = screen.Choose(height: Height, produced: Frame(completion: FrameCompletion.Rendered, surface: Image), root: root, width: Width);

        Assert.False(condition: screen.WorldShown.IsCompleted);
        Assert.Equal(expected: Image, actual: Accept(screen: screen, surface: shown));
        Assert.True(condition: screen.WorldShown.IsCompletedSuccessfully);
        Assert.False(condition: screen.IsShowing);
        Assert.DoesNotContain(expectedSubstring: "world drawn", actualString: lines.ToString());
    }
    [Fact]
    public void RotatingIncompleteImagesCannotReplaceTheScreenWithBlack() {
        var (screen, clock, _) = Make();
        var root = new WaitingRoot(wait: HostWait.Loading);

        screen.Presented(surface: screen.Open(height: Height, openedAt: 5_000_000L, root: root, width: Width));
        clock.Advance(seconds: 0.2);
        var overlay = Frame(completion: FrameCompletion.Rendered, surface: Image) with { IsPlaceholder = true };

        Assert.True(condition: Accept(screen: screen, surface: screen.Choose(height: Height, produced: overlay, root: root, width: Width)).IsCpuPixels);

        foreach (var surface in new[] { Image, OtherImage, Image }) {
            clock.Advance(seconds: 0.5);
            var chosen = screen.Choose(height: Height, produced: Frame(completion: FrameCompletion.NotYetRenderable, surface: surface), root: root, width: Width);

            Assert.True(condition: chosen.IsCpuPixels);
            screen.Presented(surface: chosen);
            Assert.True(condition: screen.IsShowing);
        }
        // Neither a placeholder over an empty scene nor an incomplete image draws the world.
        Assert.False(condition: screen.WorldShown.IsCompleted);
    }
    [Fact]
    public void AnImageStandingStillPastTheGraceBringsTheScreenBack() {
        var (screen, clock, lines) = Make();
        var root = new WaitingRoot(wait: new HostWait(Activity: "Building the world"));

        screen.Presented(surface: screen.Open(height: Height, openedAt: 5_000_000L, root: root, width: Width));
        _ = Accept(screen: screen, surface: screen.Choose(height: Height, produced: Frame(completion: FrameCompletion.Rendered, surface: Image), root: root, width: Width));
        // Leave the last present standing. Even during the grace an incomplete new output could be blank.
        clock.Advance(seconds: 0.1);
        Assert.True(condition: screen.Choose(height: Height, produced: Frame(completion: FrameCompletion.NotYetRenderable, surface: OtherImage), root: root, width: Width).IsEmpty);
        clock.Advance(seconds: (HostWaitScreen.HeldGrace.TotalSeconds - 0.2));
        Assert.True(condition: Accept(screen: screen, surface: screen.Choose(height: Height, produced: Frame(completion: FrameCompletion.NotYetRenderable, surface: default), root: root, width: Width)).IsEmpty);
        Assert.False(condition: screen.IsShowing);
        // Past it the screen takes the display, and a current frame gives it back.
        clock.Advance(seconds: 0.2);
        Assert.True(condition: Accept(screen: screen, surface: screen.Choose(height: Height, produced: Frame(completion: FrameCompletion.NotYetRenderable, surface: Image), root: root, width: Width)).IsCpuPixels);
        Assert.True(condition: screen.IsShowing);
        Assert.Contains(expectedSubstring: "the image had stood still for 1.00 s (a law's wait)", actualString: lines.ToString());
        Assert.Equal(expected: OtherImage, actual: Accept(screen: screen, surface: screen.Choose(height: Height, produced: Frame(completion: FrameCompletion.Rendered, surface: OtherImage), root: root, width: Width)));
        Assert.False(condition: screen.IsShowing);
        Assert.Equal(expected: 2, actual: screen.Waits);
    }
    [Fact]
    public async Task TheScreenRedrawsAtMostTenTimesASecondAndMovesWhileItWaits() {
        var (screen, clock, _) = await MakeWithGlyphs();
        var root = new WaitingRoot(wait: HostWait.Loading);
        var first = screen.Open(height: Height, openedAt: 5_000_000L, root: root, width: Width).Pixels.ToArray();
        var waiting = Frame(completion: FrameCompletion.NotYetRenderable, surface: default);

        clock.Advance(seconds: 0.05);
        Assert.True(condition: Accept(screen: screen, surface: screen.Choose(height: Height, produced: waiting, root: root, width: Width)).IsEmpty);
        // A replacement owed redraws at once.
        Assert.True(condition: Accept(screen: screen, surface: screen.Choose(height: Height, produced: waiting, replace: true, root: root, width: Width)).IsCpuPixels);
        clock.Advance(seconds: 0.4);

        var later = Accept(screen: screen, surface: screen.Choose(height: Height, produced: waiting, root: root, width: Width));

        Assert.True(condition: later.IsCpuPixels);
        Assert.False(condition: later.Pixels.Span.SequenceEqual(other: first));
        Assert.Equal(expected: 3, actual: root.Describes);
    }
    [Fact]
    public void KnownProgressFillsTheBar() {
        var (screen, _, _) = Make();
        var quarter = screen.Open(height: Height, openedAt: 5_000_000L, root: new WaitingRoot(wait: new HostWait(Activity: "Preparing shaders for this device", Done: 1, Total: 4)), width: Width);

        var (other, _, _) = Make();
        var threeQuarters = other.Open(height: Height, openedAt: 5_000_000L, root: new WaitingRoot(wait: new HostWait(Activity: "Preparing shaders for this device", Done: 3, Total: 4)), width: Width);
        // The bar's row: the track spans two fifths of the width, and its fill the progress's share of it.
        var row = ((int)((Height / 100f) * 56.3f));
        var track = Words(surface: quarter)[((row * ((int)Width)) + ((int)(Width * 0.69f)))];

        int Filled(Surface surface) => Words(surface: surface).Slice(length: ((int)(Width * 0.4f)), start: ((row * ((int)Width)) + ((int)(Width * 0.3f)))).ToArray().Count(predicate: word => ((word != track) && (word != Words(surface: surface)[0])));

        Assert.InRange(actual: Filled(surface: quarter), low: ((int)((Width * 0.4f) * 0.2f)), high: ((int)((Width * 0.4f) * 0.3f)));
        Assert.InRange(actual: Filled(surface: threeQuarters), low: ((int)((Width * 0.4f) * 0.7f)), high: ((int)((Width * 0.4f) * 0.8f)));
    }
    [Fact]
    public void ARefusedRootIsSaidToHaveStoppedWithoutAskingItsWait() {
        var (screen, clock, lines) = Make();
        var root = new WaitingRoot(wait: HostWait.Loading);

        screen.Presented(surface: screen.Open(height: Height, openedAt: 5_000_000L, root: root, width: Width));
        clock.Advance(seconds: 0.2);
        Assert.True(condition: Accept(screen: screen, surface: screen.Choose(height: Height, produced: Frame(completion: FrameCompletion.Refused, surface: default), root: root, width: Width)).IsCpuPixels);
        Assert.Equal(expected: 1, actual: root.Describes);
        Assert.Contains(expectedSubstring: "[host.wait] This world could not be drawn", actualString: lines.ToString());
    }
    [Fact]
    public void OnlyAcceptedFramesChangeTheScreenAndARefusalOutranksAnImage() {
        var (screen, clock, lines) = Make();
        var root = new WaitingRoot(wait: HostWait.Loading);
        var openedAt = clock.Now;

        clock.Advance(seconds: 0.25);
        _ = screen.Open(height: Height, openedAt: openedAt, root: root, width: Width);
        // No present. The first attempt may have been skipped or lost.
        Assert.Empty(collection: lines.ToString());
        clock.Advance(seconds: 0.1);
        var refused = Frame(completion: FrameCompletion.Refused, surface: Image);
        var failed = screen.Choose(height: Height, produced: refused, root: root, width: Width);

        Assert.True(condition: failed.IsCpuPixels);
        screen.Presented(surface: failed);
        Assert.Contains(expectedSubstring: "0.35 s after the window opened", actualString: lines.ToString());
        Assert.Contains(expectedSubstring: "This world could not be drawn", actualString: lines.ToString());
        Assert.DoesNotContain(expectedSubstring: HostWait.Loading.Activity, actualString: lines.ToString());

        var recovered = Frame(completion: FrameCompletion.Rendered, surface: Image);

        _ = screen.Choose(height: Height, produced: recovered, root: root, width: Width);
        Assert.True(condition: screen.IsShowing);
        Assert.Equal(expected: Image, actual: Accept(screen: screen, surface: screen.Choose(height: Height, produced: recovered, root: root, width: Width)));
        Assert.False(condition: screen.IsShowing);

        // A revoked image cannot stand for the usual grace. A bare clear would leave the window blank.
        var withdrawn = Frame(completion: FrameCompletion.NotYetRenderable, surface: default);

        Assert.True(condition: screen.Choose(height: Height, produced: withdrawn, replace: true, root: root, width: Width).IsCpuPixels);
    }
    [Fact]
    public void WhileTheRootsFramesShowItReadsNothing() {
        var (screen, clock, lines) = Make();
        var root = new WaitingRoot(wait: HostWait.Loading);

        for (var frame = 0; (frame < 100); frame++) {
            clock.Advance(seconds: 0.05);
            Assert.Equal(expected: Image, actual: Accept(screen: screen, surface: screen.Choose(height: Height, produced: Frame(completion: FrameCompletion.Rendered, surface: Image), root: root, width: Width)));
        }

        Assert.Equal(expected: 0, actual: root.Describes);
        Assert.Equal(expected: 0, actual: screen.Waits);
        Assert.Empty(collection: lines.ToString());
    }
    // The windowed host's own loop: its first present is the wait screen, before the root has produced a frame, and the
    // root's first image replaces it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWindowOpensOnTheWaitScreenBeforeTheRootsFirstFrame(bool hide) {
        var events = new List<string>();
        var presenter = new RecordingPresenter(events: events);
        var root = new FirstImageRoot(events: events, waitingFrames: 3);
        var builder = Host.CreateApplicationBuilder(settings: new HostApplicationBuilderSettings { DisableDefaults = true });

        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ISurfacePresenter>(implementationInstance: presenter);
        builder.Services.AddSingleton<INativeWindowFactory>(implementationInstance: new OpenWindowFactory(events: events, polls: 15, visibility: poll => (!hide || (poll < 6) || (poll >= 12))));
        builder.Services.AddSingleton<IRenderRoot>(implementationInstance: root);
        builder.Services.AddSingleton(implementationInstance: new HostCapabilityContribution(CapabilityType: typeof(IGpuDeviceContext), Instance: new WindowedHostFixture.NeverInitializedDeviceContext(services: new Puck.Testing.RefusingGpuDevice().Services), IsHeld: false));
        builder.Services.AddLauncherTerminal();

        using var host = builder.Build();
        var screen = host.Services.GetRequiredService<HostWaitScreen>();

        await WindowedHostFixture.RunAsync(host: host);

        if (hide) {
            var hidden = events.SkipWhile(predicate: item => (item != "hidden")).TakeWhile(predicate: item => (item != "restored")).ToArray();

            Assert.Contains(collection: hidden, expected: "hidden");
            Assert.Single(collection: hidden, predicate: item => (item == "produce"));
            Assert.DoesNotContain(collection: hidden, filter: item => item.StartsWith(comparisonType: StringComparison.Ordinal, value: "present:"));
            Assert.Contains(expected: "present:image", collection: events.SkipWhile(predicate: item => (item != "restored")));
        }
        Assert.Equal(expected: "present:pixels", actual: events[0]);
        Assert.False(condition: presenter.FirstReplaced);
        Assert.Contains(collection: events, expected: "present:image");
        Assert.True(condition: (events.IndexOf(item: "produce") > 0));
        Assert.False(condition: screen.IsShowing);
        Assert.Equal(expected: 1, actual: screen.Waits);
        Assert.DoesNotContain(collection: events.Skip(count: (events.IndexOf(item: "present:image") + 1)), expected: "present:pixels");
    }

    private sealed class FirstImageRoot(List<string> events, int waitingFrames) : IRenderRoot {
        private int m_frames;

        public void Dispose() { }
        public RootFrame ProduceFrame(in FrameContext context) {
            events.Add(item: "produce");

            return ((++m_frames > waitingFrames)
                ? Frame(completion: FrameCompletion.Rendered, surface: Image)
                : Frame(completion: FrameCompletion.NotYetRenderable, surface: default));
        }
    }
    private sealed class RecordingPresenter(List<string> events) : ISurfacePresenter {
        public bool FirstReplaced { get; private set; }
        public DisplayOutput? Output => null;

        public void Activate(NativeSurfaceBinding binding, uint width, uint height) { }
        public void BeginFrame(uint width, uint height) { }
        public void Deactivate() { }
        public void Dispose() { }
        public bool Present(Surface surface) {
            if (surface.IsEmpty) { return false; }
            if (events.Count == 0) { FirstReplaced = surface.ReplacesShown; }
            events.Add(item: (surface.IsCpuPixels ? "present:pixels" : "present:image"));

            return true;
        }
    }
    private sealed class OpenWindowFactory(int polls, Func<int, bool> visibility, List<string> events) : INativeWindowFactory {
        public INativeWindow Create() => new OpenWindow(events: events, polls: polls, visibility: visibility);
    }
    // A window that stays open for a number of event polls, then closes.
    private sealed class OpenWindow(int polls, Func<int, bool> visibility, List<string> events) : INativeWindow, IWindowInputSource {
        private int m_polls;

        public NativeDisplayKind DisplayKind => default;
        public bool HasPainted => true;
        public uint Height => HostWaitScreenLawTests.Height;
        public bool IsOpen => (m_polls < polls);
        public bool IsVisible => visibility(m_polls);
        public ulong ResizeCount => 0UL;
        public string Title => "wait screen law";
        public uint Width => HostWaitScreenLawTests.Width;

        public void Close() => m_polls = polls;
        public NativeSurfaceBinding CreateSurfaceBinding() => default;
        public void Dispose() { }
        public void PollEvents() {
            var visible = IsVisible;

            m_polls++;
            if (visible != IsVisible) { events.Add(item: (IsVisible ? "restored" : "hidden")); }
        }
        public void Show(Surface opening = default) {
            Assert.True(condition: opening.IsCpuPixels);
            Assert.Equal(expected: (Width, Height), actual: (opening.Width, opening.Height));
            Assert.True(condition: (Marked(from: 0.55f, surface: opening, to: 0.59f) > 0));
        }
        public bool TryDequeueInput(out WindowInputEvent inputEvent) {
            inputEvent = default;

            return false;
        }
    }
}
