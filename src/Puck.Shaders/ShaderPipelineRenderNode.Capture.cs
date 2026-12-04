using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;

namespace Puck.Shaders;

// The capture of the published output: a surface format read back as it is, any other image through the display encode.
public sealed partial class ShaderPipelineRenderNode {
    [SideTable(reason: "attaches the capture companion a readback was issued with to its buffer")]
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], Action<string>> m_captureCompanions = new();
    /// <summary>Captures immutable companion data on the render thread and returns its file writer. Invoked while
    /// the exact source frame is retained; presented encodes run later and receive only the captured closure.</summary>
    public Func<Action<string>?>? CaptureCompanionFactory { get; set; }
    /// <summary>Whether all companion encoders are ready; a false result retains the pending capture.</summary>
    public Func<bool>? CaptureCompanionReady { get; set; }
    /// <summary>Starts any display encoder an image needs and checks that it can be read without losing a capture.</summary>
    /// <param name="image">The retained source image.</param>
    /// <returns>Whether a same-device image and its encoder are ready.</returns>
    public bool CanReadPresented(in Surface image) => !image.IsEmpty && image.IsSameDeviceImage &&
        (Surface.IsSurfaceFormat(image.Format) || EncoderReady());
    /// <summary>Polls a pending capture against the last published image without rendering another sample.</summary>
    public void PollCapture() => CaptureIfPending();
    /// <summary>Reads back an image the display presents this frame for a presented capture
    /// (<see cref="FrameCaptureMode.Presented"/>): a surface format as it is, any other image through the display
    /// encode's SDR. The read waits for the device to finish the image's submissions.</summary>
    /// <param name="image">The presented image, a same-device image the frame's submissions have written.</param>
    /// <param name="layout">The layout the image was published in, which the read leaves it in.</param>
    /// <param name="rgba">Returns a copy of the pixels, four bytes a pixel, rows top to bottom, which the caller owns;
    /// empty when the read waits.</param>
    /// <returns><see langword="false"/> while the display encode an image of another format needs is building.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="image"/> is empty or not a same-device image.</exception>
    /// <exception cref="DeviceLostException">The read lost the graphics device.</exception>
    public bool TryReadPresented(in Surface image, GpuImageLayout layout, out byte[] rgba) {
        rgba = [];
        if (CaptureCompanionReady?.Invoke() == false) { return false; }

        if (
            image.IsSameDeviceImage &&
            !Surface.IsSurfaceFormat(format: image.Format) &&
            !EncoderReady()
        ) {
            return false;
        }

        rgba = CallerOwned(pixels: ReadPixels(image: in image, layout: layout));
        if (CaptureCompanionFactory?.Invoke() is { } companion) { m_captureCompanions.Add(rgba, companion); }

        return true;
    }
    /// <summary>Writes one presented frame's PNG (<see cref="FrameCaptureRequest.Present"/>) and closes it before
    /// returning; it runs on the thread pool.</summary>
    /// <param name="path">The PNG path.</param>
    /// <param name="rgba">The pixels, four bytes a pixel.</param>
    /// <param name="width">The width, in pixels.</param>
    /// <param name="height">The height, in pixels.</param>
    /// <exception cref="NotSupportedException">The PNG encoder is unavailable.</exception>
    public void EncodePresented(string path, byte[] rgba, int width, int height) {
        m_capturePng.ThrowIfUnavailable(path: path);
        _ = (m_capturePng.TryWrite(height: height, path: path, rgba: rgba, width: width)
            ? true
            : throw new NotSupportedException(message: "PNG capture is unavailable."));
        if (m_captureCompanions.TryGetValue(rgba, out var companion)) {
            companion(path);
            _ = m_captureCompanions.Remove(rgba);
        }
    }

    // A capture armed after a selection reads that selection: while its preview builds, the published image is still the
    // previous selection's, so the capture waits for the frame that publishes the new one. It likewise waits past an image
    // rendered at an extent the node was not asked for (ShownAtItsExtent). A published image no surface
    // carries (a float working image) is captured through the display encode's SDR, which waits while its pipeline
    // builds and moves the image out of the layout it was published in to sample it, and back.
    private void CaptureIfPending() {
        if (m_capture.PendingPath is not null && CaptureCompanionReady?.Invoke() == false) { return; }
        if (
            (m_previewRequest is not null) ||
            !m_publishedAtRequestedExtent
        ) {
            return;
        }
        if (
            (m_capture.PendingPath is not null) &&
            m_lastSurface.IsSameDeviceImage &&
            !Surface.IsSurfaceFormat(format: m_lastSurface.Format) &&
            !EncoderReady()
        ) {
            return;
        }

        m_capture.Serve(
            failureLabel: "[capture] failed",
            frame: m_publishedFrame,
            label: m_publishedLabel,
            tick: m_publishedStateTick,
            writer: (m_captureWriter ??= path => {
                m_capturePng.ThrowIfUnavailable(path: path);

                var pixels = ReadPixels(image: in m_lastSurface, layout: m_publishedLayout);
                var companion = CaptureCompanionFactory?.Invoke();

                if (!m_capturePng.TryWrite(
                    height: ((int)m_lastSurface.Height),
                    path: path,
                    rgba: pixels,
                    width: ((int)m_lastSurface.Width)
                )) {
                    throw new NotSupportedException(message: "PNG capture is unavailable.");
                }

                var stamp = m_capture.Serving?.MeasurementStamp;

                EngineDiagnostics.For(source: "Puck.Shaders")?.WriteLine(value: ((stamp is { Length: > 0 })
                    ? $"[capture] {m_name} ({stamp}) -> {path}"
                    : $"[capture] {m_name} -> {path}"));
                companion?.Invoke(path);
            })
        );
    }
    // Whether the display encode an image of a non-surface format is read through has built, starting its build.
    private bool EncoderReady() => (m_encoder ??= new SurfaceEncoder(
        device: m_device,
        directX: m_directX,
        owner: m_name,
        pipelines: m_pipelines
    )).IsReady;
    // Hands over a read's pixels: a readback returns a whole array the caller owns, so it is taken as is, never copied.
    private static byte[] CallerOwned(ReadOnlyMemory<byte> pixels) =>
        ((System.Runtime.InteropServices.MemoryMarshal.TryGetArray(memory: pixels, segment: out var whole) &&
            (whole.Offset == 0) && (whole.Count == whole.Array!.Length))
            ? whole.Array
            : pixels.ToArray());
    // Reads a completed same-device image back as RGBA8: a surface format through the node's readback, which sizes its
    // staging buffer to the image, any other through the display encode's SDR.
    private ReadOnlyMemory<byte> ReadPixels(in Surface image, GpuImageLayout layout) {
        if (
            image.IsEmpty ||
            !image.IsSameDeviceImage
        ) {
            throw new InvalidOperationException(message: "A completed same-device output is required for capture.");
        }

        if (!Surface.IsSurfaceFormat(format: image.Format)) {
            var encoded = m_encoder!.ReadSdr(
                height: image.Height,
                image: image.ImageHandle,
                imageView: image.ImageViewHandle,
                layout: layout,
                width: image.Width
            );

            m_readbackBytes = m_encoder.OwnedBytes;

            return encoded;
        }

        m_readback ??= m_gpu.SurfaceTransferFactory.CreateReadback();

        var pixels = m_readback.Read(
            format: image.Format,
            height: image.Height,
            sourceImageHandle: image.ImageHandle,
            sourceLayout: layout,
            width: image.Width
        );

        m_readbackBytes = m_readback.OwnedBytes;

        return pixels;
    }
}
