namespace Puck.Abstractions.Gpu;

/// <summary>
/// What a render pass does with an attachment's contents when it begins.
/// </summary>
public enum GpuAttachmentLoad : byte {
    /// <summary>Clears the attachment over the pass's area: a color attachment to opaque black (0, 0, 0, 1), a depth
    /// attachment to its <see cref="GpuDepthAttachment.ClearDepth"/>. A pass begun over the whole framebuffer discards
    /// the contents, so the attachment may begin in any layout; one begun over part of it keeps the pixels outside the
    /// area, so the attachment must already be in its attachment layout, as for <see cref="Load"/>.</summary>
    Clear = 0,
    /// <summary>Keeps the attachment's contents. The attachment must already be in its attachment layout
    /// (<see cref="GpuImageLayout.RenderTarget"/> or <see cref="GpuImageLayout.DepthAttachment"/>).</summary>
    Load = 1,
    /// <summary>Discards the contents without clearing them: the pass writes every pixel it reads. The attachment may
    /// begin in any layout.</summary>
    Discard = 2,
}
