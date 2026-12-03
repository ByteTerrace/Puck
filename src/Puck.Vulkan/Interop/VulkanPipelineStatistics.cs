using System.Globalization;
using Puck.Abstractions;
using Puck.Vulkan.Bindings;

namespace Puck.Vulkan.Interop;

/// <summary>
/// Reads a compute pipeline's driver statistics through <c>VK_KHR_pipeline_executable_properties</c> into a
/// <see cref="GpuPipelineStatistics"/>: the driver's own statistics by name, and the occupancy figures under one meaning
/// on every driver. The driver keeps statistics only for a pipeline created with <see cref="CaptureStatisticsBit"/>,
/// which <see cref="VulkanGpuPipelineFactory"/> sets on every compute pipeline of a device that enabled the extension.
/// </summary>
public static unsafe class VulkanPipelineStatistics {
    /// <summary><c>VK_PIPELINE_CREATE_CAPTURE_STATISTICS_BIT_KHR</c>.</summary>
    public const uint CaptureStatisticsBit = 0x00000040;
    private const uint FormatBool32 = 0;
    private const uint FormatInt64 = 1;
    private const uint FormatUint64 = 2;
    private const uint FormatFloat64 = 3;
    // NVIDIA sets bit 36 of its Local Memory Size statistic; the low 32 bits are the bytes.
    private const ulong LocalMemoryBytesMask = 0xFFFF_FFFFUL;
    private const uint StructureTypePipelineExecutableInfo = 1000269003;
    private const uint StructureTypePipelineExecutableProperties = 1000269002;
    private const uint StructureTypePipelineExecutableStatistic = 1000269004;
    private const uint StructureTypePipelineInfo = 1000269001;

    /// <summary>Gets whether <paramref name="device"/> can report statistics: it enabled
    /// <c>VK_KHR_pipeline_executable_properties</c> and resolved both entry points.</summary>
    /// <param name="device">The command table of the logical device.</param>
    /// <returns><see langword="true"/> when both entry points are bound.</returns>
    public static bool IsAvailable(VulkanDeviceCommands device) =>
        ((device is not null) && (device.GetPipelineExecutablePropertiesKhr != null) && (device.GetPipelineExecutableStatisticsKhr != null));

    /// <summary>Reads the statistics of the compute executable of <paramref name="pipelineHandle"/>.</summary>
    /// <param name="device">The command table of the logical device that created the pipeline.</param>
    /// <param name="pipelineHandle">The native <c>VkPipeline</c> handle of a compute pipeline, created with
    /// <see cref="CaptureStatisticsBit"/>.</param>
    /// <returns>The statistics, or <see langword="null"/> for a device without the extension, a zero handle, or a
    /// query the driver fails or answers with nothing.</returns>
    public static GpuPipelineStatistics? Read(VulkanDeviceCommands device, nint pipelineHandle) {
        if (!IsAvailable(device: device) || (pipelineHandle == 0)) {
            return null;
        }

        var info = new VkPipelineInfoKhr {
            Pipeline = pipelineHandle,
            SType = StructureTypePipelineInfo,
        };
        var executableCount = 0u;

        if ((device.GetPipelineExecutablePropertiesKhr(device.Handle, &info, &executableCount, null) != VkResult.Success) || (executableCount == 0u)) {
            return null;
        }

        var properties = new VkPipelineExecutablePropertiesKhr[executableCount];

        for (var index = 0; (index < properties.Length); index++) {
            properties[index].SType = StructureTypePipelineExecutableProperties;
        }

        fixed (VkPipelineExecutablePropertiesKhr* propertiesPointer = properties) {
            if (device.GetPipelineExecutablePropertiesKhr(device.Handle, &info, &executableCount, propertiesPointer) != VkResult.Success) {
                return null;
            }
        }

        // A compute pipeline has one executable, its compute shader.
        var executableInfo = new VkPipelineExecutableInfoKhr {
            ExecutableIndex = 0u,
            Pipeline = pipelineHandle,
            SType = StructureTypePipelineExecutableInfo,
        };
        var statisticCount = 0u;

        if ((device.GetPipelineExecutableStatisticsKhr(device.Handle, &executableInfo, &statisticCount, null) != VkResult.Success) || (statisticCount == 0u)) {
            return null;
        }

        var statistics = new VkPipelineExecutableStatisticKhr[statisticCount];

        for (var index = 0; (index < statistics.Length); index++) {
            statistics[index].SType = StructureTypePipelineExecutableStatistic;
        }

        var all = new List<KeyValuePair<string, string>>(capacity: (int)statisticCount);
        var subgroupSize = (int)properties[0].SubgroupSize;
        int? registers = null;
        int? waves = null;
        int? spilled = null;
        long? privateBytes = null;
        long? sharedBytes = null;

        fixed (VkPipelineExecutableStatisticKhr* statisticsPointer = statistics) {
            if (device.GetPipelineExecutableStatisticsKhr(device.Handle, &executableInfo, &statisticCount, statisticsPointer) != VkResult.Success) {
                return null;
            }

            for (var index = 0u; (index < statisticCount); index++) {
                var statistic = &statisticsPointer[index];
                var name = Utf8(text: statistic->Name);
                var value = statistic->Value;

                all.Add(item: new(key: name, value: ValueOf(format: statistic->Format, value: value)));

                // Each driver's names for the figures GpuPipelineStatistics carries: RADV (VGPRs, Subgroups per SIMD,
                // Spilled VGPRs, Scratch size per subgroup, LDS size) and NVIDIA (Register Count, Local Memory Size per
                // thread, Shared Memory Size).
                switch (name) {
                    case "VGPRs" or "Register Count":
                        registers = (int)value;
                        break;
                    case "Subgroups per SIMD":
                        waves = (int)value;
                        break;
                    case "Spilled VGPRs":
                        spilled = (int)value;
                        break;
                    case "Scratch size":
                        privateBytes = ((subgroupSize > 0) ? ((long)value / subgroupSize) : null);
                        break;
                    case "Local Memory Size":
                        privateBytes = (long)(value & LocalMemoryBytesMask);
                        break;
                    case "LDS size" or "Shared Memory Size":
                        sharedBytes = (long)value;
                        break;
                }
            }
        }

        return new GpuPipelineStatistics(
            All: all,
            PrivateBytes: privateBytes,
            Registers: registers,
            SharedBytes: sharedBytes,
            SpilledRegisters: spilled,
            SubgroupSize: subgroupSize,
            WavesPerSimd: waves
        );
    }

    /// <summary>Writes <paramref name="statistics"/> as one <c>[pipeline-statistics]</c> line on standard error: the
    /// pipeline's name, its subgroup size and every statistic the driver reported.</summary>
    /// <param name="name">The pipeline's name, as the creator named it.</param>
    /// <param name="statistics">The statistics <see cref="Read"/> returned.</param>
    public static void Report(string name, GpuPipelineStatistics statistics) {
        ArgumentNullException.ThrowIfNull(statistics);

        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[pipeline-statistics] {name} (compute, subgroup {statistics.SubgroupSize.ToString(provider: CultureInfo.InvariantCulture)}): {string.Join(separator: "; ", values: statistics.All.Select(selector: static s => $"{s.Key}={s.Value}"))}");
    }

    private static string ValueOf(uint format, ulong value) => format switch {
        FormatBool32 => (((uint)value) != 0u) ? "true" : "false",
        FormatInt64 => ((long)value).ToString(provider: CultureInfo.InvariantCulture),
        FormatUint64 => value.ToString(provider: CultureInfo.InvariantCulture),
        FormatFloat64 => BitConverter.UInt64BitsToDouble(value: value).ToString(provider: CultureInfo.InvariantCulture),
        _ => value.ToString(provider: CultureInfo.InvariantCulture),
    };

    private static string Utf8(byte* text) => (System.Runtime.InteropServices.Marshal.PtrToStringUTF8(ptr: (nint)text) ?? string.Empty);
}
