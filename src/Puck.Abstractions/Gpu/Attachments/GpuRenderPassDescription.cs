namespace Puck.Abstractions.Gpu;

/// <summary>One color attachment of a render pass.</summary>
/// <param name="Format">The attachment's color format.</param>
/// <param name="Load">What the pass does with the contents when it begins.</param>
/// <param name="Store">What the pass does with the contents when it ends.</param>
/// <param name="FinalLayout">The layout the attachment ends in: <see cref="GpuImageLayout.RenderTarget"/>, where the
/// caller records any later transition itself, or <see cref="GpuImageLayout.ShaderReadOnly"/>, where the pass leaves it
/// ready for a later fragment shader to sample.</param>
public readonly record struct GpuColorAttachment(GpuPixelFormat Format, GpuAttachmentLoad Load, GpuAttachmentStore Store, GpuImageLayout FinalLayout);
/// <summary>The depth attachment of a render pass. It begins and ends in <see cref="GpuImageLayout.DepthAttachment"/>,
/// unless its load discards or clears, when it may begin in any layout.</summary>
/// <param name="Format">The attachment's depth format.</param>
/// <param name="Load">What the pass does with the contents when it begins.</param>
/// <param name="Store">What the pass does with the contents when it ends.</param>
/// <param name="ClearDepth">The depth a <see cref="GpuAttachmentLoad.Clear"/> load writes, in [0, 1]: 1
/// (<see cref="DefaultClearDepth"/>) for a depth test that keeps the nearer of smaller depths, 0 for a reversed-Z test
/// that keeps the greater.</param>
public readonly record struct GpuDepthAttachment(GpuPixelFormat Format, GpuAttachmentLoad Load, GpuAttachmentStore Store, float ClearDepth = GpuDepthAttachment.DefaultClearDepth) {
    /// <summary>The depth an attachment clears to when it names none: the far end of a depth test that keeps smaller
    /// depths.</summary>
    public const float DefaultClearDepth = 1f;
}
/// <summary>
/// The attachments one render pass draws into, as formats and load and store operations: what a graphics pipeline is
/// created against (<see cref="IGpuPipelineFactory"/>). The images come later, in an <see cref="IGpuFramebuffer"/>. A
/// pass with no attachment rasterizes over its framebuffer's extent and writes only through its pipelines' read-write
/// bindings, so it must allow shader writes (<see cref="ShaderWrites"/>), as the glass sums' raster does.
/// </summary>
/// <param name="Colors">The color attachments, in shader output order (<c>SV_Target0</c> first); at most
/// <see cref="MaxColorAttachments"/>.</param>
/// <param name="Depth">The depth attachment, or <see langword="null"/> for none.</param>
/// <param name="ShaderWrites">Whether the pipelines drawn in the pass may write through a read-write binding from their
/// shaders (<see cref="GpuPipelineLayoutDescription.ShaderWrites"/>), as a fragment stage counting its work does:
/// Direct3D 12 then opens the pass with <c>D3D12_RENDER_PASS_FLAG_ALLOW_UAV_WRITES</c>, which a UAV write inside a
/// render pass requires, and refuses a pipeline that writes against a pass that does not allow it.</param>
public sealed record GpuRenderPassDescription(IReadOnlyList<GpuColorAttachment> Colors, GpuDepthAttachment? Depth = null, bool ShaderWrites = false) {
    /// <summary>The most color attachments a render pass may have on every backend.</summary>
    public const int MaxColorAttachments = 8;

    /// <summary>Gets whether the pass has no attachment at all: its draws write only through bindings, and its
    /// framebuffers state their extent (<see cref="IGpuRenderPassFactory.CreateFramebuffer"/>).</summary>
    public bool HasNoAttachment => ((Colors.Count == 0) && (Depth is null));

    /// <summary>Refuses a render pass with no attachment that does not allow shader writes, too many color attachments, a
    /// color attachment in a depth format or a depth attachment in a color format, an undefined operation, a color final
    /// layout other than <see cref="GpuImageLayout.RenderTarget"/> or <see cref="GpuImageLayout.ShaderReadOnly"/>, or a
    /// depth clear value outside [0, 1].</summary>
    /// <exception cref="ArgumentException">The description breaks one of those rules.</exception>
    public void Validate() {
        ArgumentNullException.ThrowIfNull(Colors);

        if (HasNoAttachment && !ShaderWrites) {
            throw new ArgumentException(message: "A render pass with no attachment draws nothing unless its shaders write through bindings (ShaderWrites).");
        }

        if (Colors.Count > MaxColorAttachments) {
            throw new ArgumentException(message: $"A render pass has at most {MaxColorAttachments} color attachments; this one has {Colors.Count}.");
        }

        foreach (var color in Colors) {
            if (
                !Enum.IsDefined(value: color.Format) ||
                GpuPixelFormats.IsDepth(format: color.Format)
            ) {
                throw new ArgumentException(message: $"A color attachment needs a color format; {color.Format} is not one.");
            }

            if (
                !Enum.IsDefined(value: color.Load) ||
                !Enum.IsDefined(value: color.Store)
            ) {
                throw new ArgumentException(message: "A color attachment's load and store operations must be defined.");
            }

            if (color.FinalLayout is not (GpuImageLayout.RenderTarget or GpuImageLayout.ShaderReadOnly)) {
                throw new ArgumentException(message: $"A color attachment ends in RenderTarget or ShaderReadOnly, not {color.FinalLayout}.");
            }
        }

        if (Depth is { } depth) {
            if (!GpuPixelFormats.IsDepth(format: depth.Format)) {
                throw new ArgumentException(message: $"A depth attachment needs a depth format; {depth.Format} is not one.");
            }

            if (
                !Enum.IsDefined(value: depth.Load) ||
                !Enum.IsDefined(value: depth.Store)
            ) {
                throw new ArgumentException(message: "A depth attachment's load and store operations must be defined.");
            }

            if (!(depth.ClearDepth is >= 0f and <= 1f)) {
                throw new ArgumentException(message: $"A depth attachment clears to a depth in [0, 1], not {depth.ClearDepth}.");
            }
        }
    }
}
