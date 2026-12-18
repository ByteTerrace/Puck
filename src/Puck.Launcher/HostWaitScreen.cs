using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.Text;

namespace Puck.Launcher;

/// <summary>
/// The window's wait screen: what the display shows while the render root has nothing current to show, so a player never
/// faces a blank or frozen window without knowing that Puck is working. It shows from the window's first frame until the
/// root's first image, and again whenever the root's image has gone without a current frame for <see cref="HeldGrace"/>: a world reloaded, a seat carried into a world not yet resident. It says what the root waits
/// for in its player's words (<see cref="IRenderRoot.DescribeWait"/>), how far that has come where it can be known, and how
/// long the wait has lasted, and it moves while it waits, so a still screen is never mistaken for a working one. A root
/// that refuses its frame is said to have stopped instead.
/// <para>
/// It is drawn on the CPU into the window's extent and handed to the presenter as CPU pixels, which every presenter's
/// display encode draws (<see cref="Surface.CpuPixels"/>), so it needs no pipeline of its own and shows on every backend
/// and display. It redraws at most <see cref="RedrawHertz"/> times a second and presents nothing between redraws, the
/// window keeping the last one. While the root's frames show it reads nothing and draws nothing. Its text is the engine's
/// mono face (<see cref="HostWaitGlyphs"/>), prepared off the frame's thread; until it is ready the screen draws its bar
/// alone.
/// </para>
/// <para>
/// The first accepted present names the screen on the run log. Later waits and changes of activity go to the diagnostics. Presentation only: nothing in simulation state reads it.
/// </para>
/// </summary>
public sealed class HostWaitScreen {
    /// <summary>How long the root's image may stand still, after the root has shown one, before the wait screen takes the
    /// display: long enough that a hold a player barely notices never flashes it.</summary>
    public static readonly TimeSpan HeldGrace = TimeSpan.FromSeconds(value: 1);
    /// <summary>How many times a second, at most, the wait screen redraws.</summary>
    public const int RedrawHertz = 10;
    /// <summary>The diagnostic source the screen's lines are written to.</summary>
    public const string DiagnosticSource = "Puck.Launcher";

    // Colors in the working space the display encode reads (sRGB-encoded), as little-endian RGBA words.
    private const uint Background = 0xFF171212;
    private const uint TitleColor = 0xFFF5F2F2;
    private const uint ActivityColor = 0xFFE6E0E0;
    private const uint DetailColor = 0xFFA69A9A;
    private const uint HintColor = 0xFF887C7C;
    private const uint TrackColor = 0xFF332A2A;
    private const uint FillColor = 0xFFFFA86F;
    private const uint SweepColor = 0xFFFFD2B4;

    private readonly TimeProvider m_time;
    private readonly long m_processStart;
    private readonly TextWriter? m_writer;
    private readonly Task<FontAtlas?> m_glyphs;
    private readonly TaskCompletionSource m_worldShown = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

    private byte[] m_pixels = [];
    private uint m_width;
    private uint m_height;
    // Whether a current root image has reached the display, and whether this attempt offers one.
    private bool m_rootShown;
    private bool m_current;
    // When the root's frames stopped showing a current, changing image; zero while they show one.
    private long m_stillSince;
    // Whether the screen holds the display, since when, and the moment its elapsed clock counts from.
    private bool m_active;
    private bool m_shown;
    private bool m_refused;
    private string? m_reason;
    private string? m_reported;
    private long m_countsFrom;
    private long m_nextRedraw;
    private bool m_glyphsDrawn;
    private string? m_activity;
    private long m_windowOpened;
    private int m_waits;

    /// <summary>Initializes a new instance of the <see cref="HostWaitScreen"/> class, starting its glyphs' preparation
    /// (<see cref="HostWaitGlyphs.Prepare"/>).</summary>
    /// <param name="time">The clock its animation and its lines read.</param>
    /// <param name="processStart">The process's start on <paramref name="time"/>'s timeline
    /// (<see cref="ProcessClock.StartTimestamp"/> on the system's), which a boot's wait is counted and its lines timed
    /// from.</param>
    /// <param name="writer">Where its lines go, or <see langword="null"/> for the engine diagnostics.</param>
    /// <exception cref="ArgumentNullException"><paramref name="time"/> is <see langword="null"/>.</exception>
    public HostWaitScreen(TimeProvider time, long processStart, TextWriter? writer = null) {
        ArgumentNullException.ThrowIfNull(argument: time);

        m_time = time;
        m_processStart = processStart;
        m_writer = writer;
        m_glyphs = HostWaitGlyphs.Prepare();
    }

    /// <summary>Gets whether the wait screen holds the display.</summary>
    public bool IsShowing => m_shown;
    /// <summary>Gets how many times the wait screen has taken the display.</summary>
    public int Waits => m_waits;
    /// <summary>Gets a task that completes when the world is first drawn: the presenter accepted the root's first current
    /// image, one that is rendered, not empty and no placeholder (<see cref="RootFrame.IsPlaceholder"/>), in place of the
    /// wait screen. It is the one moment a person waiting at the start first sees the world, which the run log names
    /// (<c>[run: world drawn …]</c>); the world showing whole is the boot's own later stage. Never completes on a window
    /// whose root shows no image.</summary>
    public Task WorldShown => m_worldShown.Task;

    private double Seconds(long from, long to) => m_time.GetElapsedTime(startingTimestamp: from, endingTimestamp: to).TotalSeconds;
    private void Note(string line) => EngineDiagnostics.For(source: DiagnosticSource, writer: m_writer)?.WriteLine(value: line);

    /// <summary>Takes the display for the window's first frame, before the root has produced one, so the wait screen shows
    /// as the window opens.</summary>
    /// <param name="root">The root whose wait the screen describes.</param>
    /// <param name="width">The window's width, in pixels.</param>
    /// <param name="height">The window's height, in pixels.</param>
    /// <param name="openedAt">The timestamp just before the window was shown.</param>
    /// <returns>The screen's surface.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> is <see langword="null"/>.</exception>
    public Surface Open(IRenderRoot root, uint width, uint height, long openedAt) {
        ArgumentNullException.ThrowIfNull(argument: root);

        var now = m_time.GetTimestamp();

        m_current = false;
        m_windowOpened = openedAt;
        m_stillSince = now;
        Begin(now: now, render: FrameRender.Waiting(reason: "the root has produced no frame"));

        return Draw(force: true, height: height, now: now, refused: false, root: root, width: width);
    }
    /// <summary>Chooses what the display shows for a produced frame: the root's surface while its frames show a current
    /// image, else the wait screen, redrawn when due, or the empty surface between redraws, which presents
    /// nothing and leaves the screen standing.</summary>
    /// <param name="produced">The frame the root produced.</param>
    /// <param name="root">The root, whose wait the screen describes while it shows.</param>
    /// <param name="width">The window's width, in pixels.</param>
    /// <param name="height">The window's height, in pixels.</param>
    /// <param name="replace">Whether the display must stop showing what it shows now, so a standing screen redraws at
    /// once.</param>
    /// <returns>The surface to present.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> is <see langword="null"/>.</exception>
    public Surface Choose(in RootFrame produced, IRenderRoot root, uint width, uint height, bool replace = false) {
        ArgumentNullException.ThrowIfNull(argument: root);

        var surface = produced.Surface;
        var refused = (produced.Render.Completion == FrameCompletion.Refused);

        // A graph can rotate its outputs while a dependency still has no image. Its completion, never a
        // different handle, says that the frame contains the requested scene.
        m_current = (produced.Render.IsRendered && !produced.IsPlaceholder && !surface.IsEmpty);
        if (m_current) {
            return surface;
        }

        var now = m_time.GetTimestamp();

        if (refused) { m_reason = produced.Render.Reason; }
        if (m_stillSince == 0L) { m_stillSince = now; }
        if (!m_active) {
            if (!refused && !replace && m_rootShown && (Seconds(from: m_stillSince, to: now) < HeldGrace.TotalSeconds)) { return default; }

            Begin(now: now, render: produced.Render);
        }

        return Draw(force: (replace || (refused != m_refused)), height: height, now: now, refused: refused, root: root, width: width);
    }

    private void Begin(long now, FrameRender render) {
        m_active = true;
        m_reason = render.Reason;
        // A boot's wait counts from the process's start, the time its player has waited; a later one from when the image
        // stood still.
        m_countsFrom = (m_rootShown ? m_stillSince : m_processStart);
        m_nextRedraw = now;
        m_activity = null;
        m_reported = null;
    }

    /// <summary>Commits a display change only when the presenter accepted it. A skipped present keeps the previous
    /// image and leaves a changed image eligible to replace it on the next attempt.</summary>
    /// <param name="surface">The nonempty surface accepted by the presenter.</param>
    public void Presented(Surface surface) {
        if (surface.IsEmpty) { return; }

        if (m_current) {
            m_stillSince = 0L;
            m_rootShown = true;
            _ = m_worldShown.TrySetResult();
            if (m_active) {
                m_shown = m_active = false;
                m_pixels = [];
                m_width = m_height = 0U;
            }
            return;
        }

        var now = m_time.GetTimestamp();

        if (m_refused && (m_reported != m_activity)) {
            Note(line: $"[host.wait] frame refused: {m_reason}");
        }
        if (!m_shown) {
            m_shown = true;
            m_waits++;
            Note(line: (m_rootShown
                ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"[host.wait] the image had stood still for {Seconds(from: m_stillSince, to: now):0.00} s ({m_reason ?? "no reason given"})")
                : string.Create(provider: CultureInfo.InvariantCulture, handler: $"[run: wait screen shown {Seconds(from: m_processStart, to: now):F2} s after the start, {Seconds(from: m_windowOpened, to: now):F2} s after the window opened]")));
        }
        if (!string.Equals(a: m_activity, b: m_reported, comparisonType: StringComparison.Ordinal)) {
            m_reported = m_activity;
            Note(line: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[host.wait] {m_activity} (at {Seconds(from: m_processStart, to: now):0.00} s)"));
        }
    }
    // The screen's surface when a redraw is due (its interval passed, what it says changed, the extent changed, its glyphs
    // arrived or a redraw is forced), else the empty surface.
    private Surface Draw(IRenderRoot root, uint width, uint height, long now, bool refused, bool force) {
        if ((width == 0U) || (height == 0U)) { return default; }

        var glyphs = (m_glyphs.IsCompletedSuccessfully ? m_glyphs.Result : null);
        var resized = ((width != m_width) || (height != m_height));

        if (!force && !resized && (now < m_nextRedraw) && ((glyphs is null) || m_glyphsDrawn)) { return default; }

        var wait = (refused
            ? new HostWait(Activity: "This world could not be drawn")
            : root.DescribeWait());

        m_activity = wait.Activity;
        m_refused = refused;
        if (resized) {
            m_width = width;
            m_height = height;
            m_pixels = new byte[Surface.RequiredByteLength(format: GpuPixelFormat.R8G8B8A8Unorm, height: height, width: width)];
        }

        m_nextRedraw = (now + (m_time.TimestampFrequency / RedrawHertz));
        m_glyphsDrawn = (glyphs is not null);
        Render(elapsed: Seconds(from: m_countsFrom, to: now), glyphs: glyphs, refused: refused, wait: wait);

        return Surface.CpuPixels(format: GpuPixelFormat.R8G8B8A8Unorm, height: height, pixels: m_pixels, width: width);
    }
    // Draws the whole screen: the name, what the root does, a bar that fills with its progress or sweeps while that cannot
    // be known, how far it has come and how long the wait has lasted, and, for work a first start does, that a later start
    // is faster.
    private void Render(HostWait wait, double elapsed, bool refused, FontAtlas? glyphs) {
        var canvas = new Canvas(pixels: MemoryMarshal.Cast<byte, uint>(span: m_pixels), width: ((int)m_width), height: ((int)m_height));
        var unit = (canvas.Height / 100f);

        canvas.Pixels.Fill(value: Background);

        var barWidth = (canvas.Width * 0.4f);
        var barLeft = ((canvas.Width - barWidth) * 0.5f);
        var barTop = (unit * 56f);
        var barHeight = MathF.Max(x: 3f, y: (unit * 0.75f));

        canvas.FillRectangle(color: TrackColor, height: barHeight, left: barLeft, top: barTop, width: barWidth);
        if (!refused) {
            if (wait.Progress is { } progress) {
                canvas.FillRectangle(color: FillColor, height: barHeight, left: barLeft, top: barTop, width: (barWidth * ((float)progress)));
            }

            // A highlight sweeps the track once every 1.6 s whether or not the progress moves, so the screen visibly works
            // through a single long step.
            var sweep = ((float)((elapsed / 1.6) % 1.0));
            var sweepWidth = (barWidth * 0.2f);
            var sweepLeft = (barLeft + ((barWidth + sweepWidth) * sweep) - sweepWidth);
            var left = MathF.Max(x: barLeft, y: sweepLeft);
            var right = MathF.Min(x: (barLeft + barWidth), y: (sweepLeft + sweepWidth));

            if (right > left) {
                canvas.FillRectangle(color: ((wait.Progress is null) ? FillColor : SweepColor), height: barHeight, left: left, top: barTop, width: (right - left));
            }
        }
        if (glyphs is null) { return; }

        var text = new TextPainter(atlas: glyphs, canvas: canvas);
        var dots = (refused ? string.Empty : new string(c: '.', count: (((int)(elapsed * 2.5)) % 4)));
        var clock = string.Create(provider: CultureInfo.InvariantCulture, handler: $"{((int)elapsed) / 60}:{((int)elapsed) % 60:00}");
        var detail = (refused
            ? "The log names why."
            : ((wait.Total > 0)
                ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"{wait.Done} of {wait.Total}   {clock}")
                : clock));

        text.DrawCentered(baseline: (unit * 42f), color: TitleColor, em: (unit * 9f), text: "Puck");
        text.DrawCentered(baseline: (unit * 52f), color: ActivityColor, em: (unit * 3.6f), suffix: dots, text: wait.Activity);
        text.DrawCentered(baseline: (unit * 64f), color: DetailColor, em: (unit * 2.8f), text: detail);
        if (wait.FirstStartWork && !refused) {
            text.DrawCentered(baseline: (unit * 71f), color: HintColor, em: (unit * 2.4f), text: "A first start on this device takes longer; later starts reuse this work.");
        }
    }

    // The screen's pixels as RGBA words, row by row.
    private readonly ref struct Canvas(Span<uint> pixels, int width, int height) {
        public Span<uint> Pixels { get; } = pixels;
        public int Width { get; } = width;
        public int Height { get; } = height;

        public void FillRectangle(float left, float top, float width, float height, uint color) {
            var x0 = Math.Clamp(value: ((int)MathF.Round(x: left)), min: 0, max: Width);
            var x1 = Math.Clamp(value: ((int)MathF.Round(x: (left + width))), min: 0, max: Width);
            var y0 = Math.Clamp(value: ((int)MathF.Round(x: top)), min: 0, max: Height);
            var y1 = Math.Clamp(value: ((int)MathF.Round(x: (top + height))), min: 0, max: Height);

            for (var y = y0; (y < y1); y++) {
                Pixels.Slice(start: ((y * Width) + x0), length: (x1 - x0)).Fill(value: color);
            }
        }
        // Mixes a color into a pixel by its coverage, channel by channel in the working space.
        public void Blend(int x, int y, uint color, float coverage) {
            if ((coverage <= 0f) || (((uint)x) >= ((uint)Width)) || (((uint)y) >= ((uint)Height))) { return; }

            ref var pixel = ref Pixels[((y * Width) + x)];
            var keep = (1f - coverage);
            var mixed = 0xFF000000u;

            for (var shift = 0; (shift < 24); shift += 8) {
                var under = ((pixel >> shift) & 0xFFu);
                var over = ((color >> shift) & 0xFFu);

                mixed |= (((uint)MathF.Round(x: ((under * keep) + (over * coverage)))) << shift);
            }

            pixel = mixed;
        }
    }

    // Draws lines of text from a multi-channel distance-field atlas: each glyph's cell is sampled bilinearly, its three
    // channels' median read as distance and turned into coverage over the band its scale gives it on screen.
    private readonly ref struct TextPainter(FontAtlas atlas, Canvas canvas) {
        private readonly Canvas m_canvas = canvas;

        // The line's width, in pixels, at an em size.
        private float Measure(string text, float em) {
            var width = 0f;

            foreach (var character in text) {
                if (atlas.TryGetGlyph(glyph: out var glyph, unicode: character)) { width += (glyph.Advance * em); }
            }

            return width;
        }
        // Draws a line centered across the canvas on a baseline, shrunk to fit nine tenths of its width; a suffix follows
        // the centered line without moving it.
        public void DrawCentered(string text, float baseline, float em, uint color, string suffix = "") {
            var width = Measure(em: em, text: text);
            var room = (m_canvas.Width * 0.9f);

            if (width > room) {
                em *= (room / width);
                width = room;
            }

            var pen = ((m_canvas.Width - width) * 0.5f);

            foreach (var character in string.Concat(str0: text, str1: suffix)) {
                if (!atlas.TryGetGlyph(glyph: out var glyph, unicode: character)) { continue; }
                if ((glyph.AtlasBounds is { } cell) && (glyph.PlaneBounds is { } plane)) {
                    DrawGlyph(baseline: baseline, cell: cell, color: color, em: em, pen: pen, plane: plane);
                }

                pen += (glyph.Advance * em);
            }
        }
        private void DrawGlyph(FontAtlasBounds cell, FontAtlasBounds plane, float pen, float baseline, float em, uint color) {
            var image = atlas.ImageData!;
            var rgba = image.RgbaPixels;
            var left = (pen + (plane.Left * em));
            var right = (pen + (plane.Right * em));
            var top = (baseline - (plane.Top * em));
            var bottom = (baseline - (plane.Bottom * em));
            var cellWidth = (cell.Right - cell.Left);
            var cellHeight = (cell.Bottom - cell.Top);
            var range = MathF.Max(x: 1f, y: ((atlas.DistanceRange / atlas.Size) * em));

            for (var y = Math.Max(val1: 0, val2: ((int)MathF.Floor(x: top))); (y < Math.Min(val1: m_canvas.Height, val2: ((int)MathF.Ceiling(x: bottom)))); y++) {
                var v = ((cell.Top + (((y + 0.5f) - top) / (bottom - top) * cellHeight)) - 0.5f);

                for (var x = Math.Max(val1: 0, val2: ((int)MathF.Floor(x: left))); (x < Math.Min(val1: m_canvas.Width, val2: ((int)MathF.Ceiling(x: right)))); x++) {
                    var u = ((cell.Left + (((x + 0.5f) - left) / (right - left) * cellWidth)) - 0.5f);
                    var distance = Sample(cell: cell, rgba: rgba, u: u, v: v, width: image.Width);

                    m_canvas.Blend(color: color, coverage: MtsdfSampling.ComputeCoverage(screenPixelRange: range, signedDistance: distance), x: x, y: y);
                }
            }
        }
        // The median of the three distance channels, sampled bilinearly at a texel position, clamped to the glyph's own
        // cell so its neighbour's texels never bleed into it.
        private static float Sample(ReadOnlySpan<byte> rgba, int width, FontAtlasBounds cell, float u, float v) {
            var firstColumn = ((int)cell.Left);
            var firstRow = ((int)cell.Top);
            var lastColumn = (((int)cell.Right) - 1);
            var lastRow = (((int)cell.Bottom) - 1);
            var x0 = Math.Clamp(value: ((int)MathF.Floor(x: u)), min: firstColumn, max: lastColumn);
            var y0 = Math.Clamp(value: ((int)MathF.Floor(x: v)), min: firstRow, max: lastRow);
            var x1 = Math.Min(val1: (x0 + 1), val2: lastColumn);
            var y1 = Math.Min(val1: (y0 + 1), val2: lastRow);
            var fx = Math.Clamp(value: (u - MathF.Floor(x: u)), min: 0f, max: 1f);
            var fy = Math.Clamp(value: (v - MathF.Floor(x: v)), min: 0f, max: 1f);
            Span<float> channels = stackalloc float[3];

            for (var channel = 0; (channel < 3); channel++) {
                var top = ((rgba[((((y0 * width) + x0) * 4) + channel)] * (1f - fx)) + (rgba[((((y0 * width) + x1) * 4) + channel)] * fx));
                var bottom = ((rgba[((((y1 * width) + x0) * 4) + channel)] * (1f - fx)) + (rgba[((((y1 * width) + x1) * 4) + channel)] * fx));

                channels[channel] = (((top * (1f - fy)) + (bottom * fy)) / 255f);
            }

            return MtsdfSampling.Median(first: channels[0], second: channels[1], third: channels[2]);
        }
    }
}

/// <summary>The wait screen's glyphs (<see cref="HostWaitScreen"/>): the printable ASCII of the engine's shipped mono face
/// (<c>Assets/Fonts/source/JetBrainsMono-Regular.ttf</c> beside the executable) as a multi-channel distance-field atlas,
/// generated once a process on the thread pool. A composition root that opens a window starts it early
/// (<see cref="Prepare"/>), so the atlas is ready before the window opens.</summary>
public static class HostWaitGlyphs {
    /// <summary>The shipped font, relative to the executable's directory.</summary>
    public const string FontPath = "Assets/Fonts/source/JetBrainsMono-Regular.ttf";

    // The atlas's one generation. It runs beside the job pool, never behind it: it reads the shipped font, and the wait
    // screen it serves describes the very bakes and builds a first start fills the pool with.
    [OffPool(reason: OffPoolReason.Io)]
    private static readonly Lazy<Task<FontAtlas?>> Shared = new(valueFactory: static () => Task.Run(function: Generate));

    /// <summary>Starts generating the atlas, once a process, and returns its task: the atlas, or <see langword="null"/>
    /// when the font is absent or unusable, reported once to the engine diagnostics.</summary>
    /// <returns>The atlas's task.</returns>
    public static Task<FontAtlas?> Prepare() => Shared.Value;

    private static FontAtlas? Generate() {
        var path = PuckPaths.Shipped(relativePath: FontPath);
        var clock = Stopwatch.StartNew();

        try {
            var atlas = new ManagedFontAtlasGenerator().Generate(request: new FontAtlasGenerationRequest {
                FontBytes = File.ReadAllBytes(path: path),
                FontIdentifier = FontPath,
                Options = new FontAtlasGenerationOptions {
                    AllowedCodePointRanges = ["U+0020-U+007E"],
                    FontPixelSize = 48,
                },
            });

            EngineDiagnostics.For(source: HostWaitScreen.DiagnosticSource)?.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[host.wait] glyphs ready in {clock.Elapsed.TotalSeconds:0.00} s"));

            return atlas;
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or InvalidOperationException or NotSupportedException) {
            EngineDiagnostics.For(source: HostWaitScreen.DiagnosticSource)?.WriteLine(value: $"[host.wait] the wait screen's font '{path}' could not be used ({exception.Message}); it shows its bar without words.");

            return null;
        }
    }
}
