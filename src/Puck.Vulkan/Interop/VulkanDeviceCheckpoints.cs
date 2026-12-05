using System.Text;
using Puck.Vulkan.Bindings;

namespace Puck.Vulkan.Interop;

/// <summary>
/// Per-pass breadcrumbs for a device loss (<c>VK_NV_device_diagnostic_checkpoints</c>), the peer of Direct3D 12's DRED
/// breadcrumbs: every debug label a command buffer opens (<see cref="Mark"/>) also records a checkpoint whose marker
/// names the label, and after <c>VK_ERROR_DEVICE_LOST</c> the watched queue's last checkpoints (<see cref="Read"/>) say
/// which pass its work had reached at the top of the pipe and which pass every earlier pass had finished before. A device
/// without the extension marks nothing and reads why. Thread-safe.
/// </summary>
public sealed unsafe class VulkanDeviceCheckpoints {
    /// <summary>The optional device extension.</summary>
    public const string ExtensionName = "VK_NV_device_diagnostic_checkpoints";

    private const uint StageBottomOfPipe = 0x2000;
    private const uint StageTopOfPipe = 0x1;
    private const uint StructureTypeCheckpointData = 1000206000;

    private readonly delegate* unmanaged[Cdecl]<nint, nint, void> m_mark;
    private readonly delegate* unmanaged[Cdecl]<nint, uint*, VkCheckpointDataNv*, void> m_read;

    // Each marker is its label's number in the device's table, which the queue's breadcrumbs share.
    private readonly GpuLabelTable m_labels;

    private nint m_queue;

    /// <summary>Resolves the extension's entry points only when device creation enabled it.</summary>
    /// <param name="device">The owning device handle.</param>
    /// <param name="procedures">The device's procedure resolver.</param>
    /// <param name="enabled">Whether device creation enabled the extension.</param>
    /// <param name="labels">The device's label numbers, which name each checkpoint's marker.</param>
    /// <exception cref="ArgumentNullException"><paramref name="procedures"/> or <paramref name="labels"/> is
    /// <see langword="null"/>.</exception>
    public VulkanDeviceCheckpoints(nint device, VulkanProcResolver procedures, bool enabled, GpuLabelTable labels) {
        ArgumentNullException.ThrowIfNull(argument: procedures);
        ArgumentNullException.ThrowIfNull(argument: labels);

        m_labels = labels;
        if (enabled) {
            m_mark = ((delegate* unmanaged[Cdecl]<nint, nint, void>)procedures.ResolveOptionalDeviceProc(deviceHandle: device, functionName: "vkCmdSetCheckpointNV"u8));
            m_read = ((delegate* unmanaged[Cdecl]<nint, uint*, VkCheckpointDataNv*, void>)procedures.ResolveOptionalDeviceProc(deviceHandle: device, functionName: "vkGetQueueCheckpointDataNV"u8));
        }
        IsEnabled = ((m_mark != null) && (m_read != null));
    }

    /// <summary>Gets whether checkpoints are recorded and read.</summary>
    public bool IsEnabled { get; }

    /// <summary>Names the queue whose checkpoints a device loss reads: the device's graphics queue.</summary>
    /// <param name="queue">The queue handle.</param>
    public void Watch(nint queue) => m_queue = queue;
    /// <summary>Records a checkpoint naming a label as a command buffer opens it.</summary>
    /// <param name="commandBuffer">The command buffer.</param>
    /// <param name="label">The label.</param>
    public void Mark(nint commandBuffer, string label) {
        if (!IsEnabled) {
            return;
        }

        m_mark(commandBuffer, ((nint)m_labels.Number(label: label)));
    }
    /// <summary>Reads the watched queue's last checkpoints after a device loss.</summary>
    /// <returns>Each checkpoint's stage and label, or why there are none.</returns>
    public string Read() {
        if (!IsEnabled) {
            return $"{ExtensionName} unavailable.";
        }

        var count = 0u;

        m_read(m_queue, &count, null);
        if (count == 0) {
            return $"{ExtensionName}: the queue reached no checkpoint.";
        }

        var data = new VkCheckpointDataNv[count];

        for (var index = 0; (index < data.Length); index++) {
            data[index].SType = StructureTypeCheckpointData;
        }
        fixed (VkCheckpointDataNv* first = data) {
            m_read(m_queue, &count, first);
        }

        var report = new StringBuilder(value: $"{ExtensionName}: the queue's last checkpoints");

        for (var index = 0; (index < Math.Min(val1: count, val2: ((uint)data.Length))); index++) {
            var stage = data[index].Stage switch {
                StageTopOfPipe => "started",
                StageBottomOfPipe => "finished every pass before",
                var other => $"reached stage 0x{other:x} at",
            };
            var marker = data[index].PCheckpointMarker;
            var label = (((marker > 0) && (marker <= uint.MaxValue)) ? m_labels.Label(number: ((uint)marker)) : null) ?? $"unknown marker 0x{marker:x}";

            report.Append(handler: $"\n  {stage} '{label}'");
        }

        return report.ToString();
    }
}
