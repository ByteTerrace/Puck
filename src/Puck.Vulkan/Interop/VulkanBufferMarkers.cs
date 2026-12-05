using Puck.Vulkan.Interfaces;

namespace Puck.Vulkan.Interop;

/// <summary>
/// Writes a Vulkan queue's breadcrumbs (<see cref="GpuQueueBreadcrumbs"/>) with <c>VK_AMD_buffer_marker</c>'s
/// <c>vkCmdWriteBufferMarkerAMD</c>, which the queue performs into a host-visible buffer while it is still running:
/// <see cref="GpuBreadcrumbPoint.Began"/> is written at <c>TOP_OF_PIPE</c>, once every earlier command has started, and
/// <see cref="GpuBreadcrumbPoint.Completed"/> at <c>BOTTOM_OF_PIPE</c>, once every earlier command has completed. Each
/// write is one 32-bit word, so a breadcrumb is two. A device created without the extension resolves nothing
/// (<see cref="IsEnabled"/>).
/// </summary>
public sealed unsafe class VulkanBufferMarkers : IGpuBreadcrumbWriter {
    /// <summary>The optional device extension.</summary>
    public const string ExtensionName = "VK_AMD_buffer_marker";

    private const uint StageBottomOfPipe = 0x2000;
    private const uint StageTopOfPipe = 0x1;

    private readonly delegate* unmanaged[Cdecl]<nint, uint, ulong, ulong, uint, void> m_write;

    /// <summary>Initializes a new instance of the <see cref="VulkanBufferMarkers"/> class, resolving the extension's
    /// entry point only when device creation enabled it.</summary>
    /// <param name="device">The owning device handle.</param>
    /// <param name="procedures">The device's procedure resolver.</param>
    /// <param name="enabled">Whether device creation enabled the extension.</param>
    /// <exception cref="ArgumentNullException"><paramref name="procedures"/> is <see langword="null"/>.</exception>
    public VulkanBufferMarkers(nint device, VulkanProcResolver procedures, bool enabled) {
        ArgumentNullException.ThrowIfNull(argument: procedures);

        if (enabled) {
            m_write = ((delegate* unmanaged[Cdecl]<nint, uint, ulong, ulong, uint, void>)procedures.ResolveOptionalDeviceProc(deviceHandle: device, functionName: "vkCmdWriteBufferMarkerAMD"u8));
        }
        IsEnabled = (m_write != null);
    }

    /// <summary>Gets whether the device writes buffer markers.</summary>
    public bool IsEnabled { get; }

    /// <summary>Opens the breadcrumbs of a device context's graphics queue: a host-coherent buffer of
    /// <see cref="GpuQueueBreadcrumbs.SizeBytes"/>, zeroed, that the queue's markers write.</summary>
    /// <param name="deviceContext">The device context whose current logical device creates the buffer; its
    /// <see cref="VulkanDeviceCommands.BufferMarkers"/> must be enabled.</param>
    /// <param name="bufferApi">The buffer API that creates and destroys the buffer.</param>
    /// <returns>The breadcrumbs, which own the buffer.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The device's buffer markers are not enabled.</exception>
    /// <exception cref="VulkanException">The buffer could not be created.</exception>
    public static GpuQueueBreadcrumbs Open(IVulkanDeviceContext deviceContext, IVulkanBufferApi bufferApi) {
        ArgumentNullException.ThrowIfNull(argument: deviceContext);
        ArgumentNullException.ThrowIfNull(argument: bufferApi);

        var commands = deviceContext.LogicalDevice.Commands;

        if (!commands.BufferMarkers.IsEnabled) {
            throw new InvalidOperationException(message: $"The device was created without {ExtensionName}.");
        }

        var buffer = VulkanBuffer.Create(
            bufferApi: bufferApi,
            device: deviceContext,
            family: GpuQueueBreadcrumbs.BufferName.MemoryFamily(),
            memory: VulkanBufferMemory.HostCachedCoherent,
            sizeBytes: GpuQueueBreadcrumbs.SizeBytes,
            usage: VulkanBufferUsageFlags.TransferDestination
        );

        try {
            // Zero means "nothing yet"; a new allocation's first contents are not promised.
            buffer.Write<uint>(data: stackalloc uint[((int)(GpuQueueBreadcrumbs.SizeBytes / sizeof(uint)))]);

            return new GpuQueueBreadcrumbs(
                buffer: buffer,
                labels: commands.Labels,
                queue: "vulkan graphics",
                source: "Puck.Vulkan",
                writer: commands.BufferMarkers
            );
        } catch {
            buffer.Dispose();

            throw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>The buffer must have been created with <c>TRANSFER_DST</c> usage.</remarks>
    public void Write(nint commandBuffer, nint buffer, uint offsetBytes, GpuBreadcrumbPoint point, uint label, uint sequence) {
        var stage = ((point == GpuBreadcrumbPoint.Began) ? StageTopOfPipe : StageBottomOfPipe);

        m_write(commandBuffer, stage, ((ulong)buffer), offsetBytes, label);
        m_write(commandBuffer, stage, ((ulong)buffer), (offsetBytes + sizeof(uint)), sequence);
    }
}
