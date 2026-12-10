using System.Numerics;

using Puck.Abstractions.Gpu;
using Puck.Abstractions.Sources;
using Puck.Hosting;

namespace Puck.World.Client;

/// <summary>
/// An uploaded feed whose image is tightly packed sRGB B8G8R8A8 pixels held on the CPU: the one implementation of the
/// upload, the light and the reference copy every such producer shares. A <see cref="ImageSourceCadence.Static"/> feed's
/// pixels are final when it is constructed; any other cadence's are painted by <see cref="Paint"/> for each tick its source
/// instance converts, measured for <see cref="Light"/> when they changed, and stamped.
/// </summary>
public abstract class WorldBgraUploadFeed : IWorldUploadFeed, IImageSourceReference {
    private const int BytesPerPixel = 4;

    private ImageSourceStamp m_stamp;

    /// <summary>Initializes a new instance of the <see cref="WorldBgraUploadFeed"/> class.</summary>
    /// <param name="producer">The id of the producer that opened the feed.</param>
    /// <param name="width">The image's width, in pixels; positive.</param>
    /// <param name="height">The image's height, in pixels; positive.</param>
    /// <param name="cadence">The image's cadence; a static image is never painted again.</param>
    /// <param name="content">The image's content class.</param>
    /// <param name="pixels">The image's pixels, which the feed owns from here, or <see langword="null"/> for a cleared
    /// image <see cref="Paint"/> fills; a static feed passes its final pixels.</param>
    /// <exception cref="ArgumentException"><paramref name="pixels"/> is not <paramref name="width"/> by
    /// <paramref name="height"/> pixels.</exception>
    protected WorldBgraUploadFeed(string producer, int width, int height, ImageSourceCadence cadence, ImageContentClass content, byte[]? pixels = null) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: height);
        var bytes = checked((width * height) * BytesPerPixel);

        if ((pixels is not null) && (pixels.Length != bytes)) {
            throw new ArgumentException(message: $"{pixels.Length} bytes are not a {width}x{height} B8G8R8A8 image.", paramName: nameof(pixels));
        }
        Pixels = (pixels ?? new byte[bytes]);
        Descriptor = new ImageSourceDescriptor(
            Cadence: cadence,
            Color: ImageColorEncoding.Srgb,
            Content: content,
            Format: ImagePixelFormat.B8G8R8A8Unorm,
            Height: ((uint)height),
            Producer: producer,
            Transport: ImageSourceTransport.Uploaded,
            Width: ((uint)width)
        );
        if (cadence == ImageSourceCadence.Static) {
            Light = WorldImageLight.Average(bgra: Pixels);
            m_stamp = new ImageSourceStamp(Sequence: 1UL, Tick: 0UL);
        }
    }

    /// <inheritdoc/>
    public ImageSourceDescriptor Descriptor { get; }
    /// <inheritdoc/>
    public virtual string? Fault => null;
    /// <inheritdoc/>
    public Vector3 Light { get; private set; }
    /// <summary>Gets the image's pixels, row-major from the top-left, four bytes each in B, G, R, A order.</summary>
    protected byte[] Pixels { get; }

    /// <inheritdoc/>
    /// <remarks>The pixels are managed memory; a feed that holds anything else releases it in
    /// <see cref="Dispose(bool)"/>.</remarks>
    public void Dispose() {
        Dispose(disposing: true);
        GC.SuppressFinalize(obj: this);
    }
    /// <inheritdoc/>
    /// <exception cref="ArgumentNullException"><paramref name="region"/> is <see langword="null"/>.</exception>
    public FrameRender Write(long tick, GpuRegion region) {
        ArgumentNullException.ThrowIfNull(argument: region);

        if (Descriptor.Cadence != ImageSourceCadence.Static) {
            var at = ((ulong)Math.Max(val1: 0L, val2: tick));

            // An image that did not change keeps the light it was measured at.
            if (Paint(tick: at)) { Light = WorldImageLight.Average(bgra: Pixels); }
            m_stamp = new ImageSourceStamp(Sequence: (m_stamp.Sequence + 1UL), Tick: at);
        }
        _ = region.Write(bytes: Pixels, offset: ImageSourceUploadLayout.HeaderBytes);

        return FrameRender.Rendered;
    }
    /// <inheritdoc/>
    /// <remarks>States the last image written, or nothing before a changing feed's first write.</remarks>
    public bool TryWriteReference(Span<byte> rgba, out ImageSourceStamp stamp) {
        stamp = m_stamp;
        if (m_stamp.Sequence == 0UL) {
            return false;
        }
        ImageSourceConversion.BgraToRgba(bgra: Pixels, rgba: rgba);

        return true;
    }

    /// <summary>Releases what a feed holds beside its pixels; nothing, for a feed that holds only those.</summary>
    /// <param name="disposing">Whether the feed is being disposed rather than finalized.</param>
    protected virtual void Dispose(bool disposing) { }
    /// <summary>Paints <see cref="Pixels"/> for a tick; a static feed is never painted.</summary>
    /// <param name="tick">The completed simulation tick the frame presents, never negative.</param>
    /// <returns><see langword="true"/> when the pixels changed, so <see cref="Light"/> is measured again; a feed whose
    /// image is the one it last painted leaves them alone and returns <see langword="false"/>.</returns>
    protected virtual bool Paint(ulong tick) => false;
}
