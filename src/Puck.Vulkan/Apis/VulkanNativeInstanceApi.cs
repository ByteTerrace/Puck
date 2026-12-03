using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;

namespace Puck.Vulkan;

/// <summary>
/// The native implementation of <see cref="IVulkanInstanceApi"/>, marshaling to the <c>vkCreateInstance</c>
/// and <c>vkDestroyInstance</c> entry points resolved from the Vulkan loader.
/// </summary>
public unsafe sealed class VulkanNativeInstanceApi : IVulkanInstanceApi {
    private const uint DebugMessageSeverityError = 0x00001000;    // VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT
    private const uint DebugMessageSeverityWarning = 0x00000100; // VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT
    private const uint DebugMessageTypeAll = 0x00000007;          // general | validation | performance
    private const uint VkStructureTypeApplicationInfo = 0;
    private const uint VkStructureTypeDebugUtilsMessengerCreateInfoExt = 1000128004;
    private const uint VkStructureTypeInstanceCreateInfo = 1;
    // Request Vulkan 1.3 as the hard floor: SPIR-V 1.6 is core in 1.3, and every Puck kernel now
    // compiles at -fspv-target-env=vulkan1.3, so a lower instance would refuse those modules at
    // vkCreateShaderModule. 1.3 also makes core vkGetPhysicalDeviceFeatures2, buffer-device-address,
    // and subgroup-size-control available. All four supported GPUs (RTX 2060, RTX 4070, Steam Machine
    // [RDNA3], Steam Deck [RDNA2]) expose 1.3 on current drivers; pre-1.1 loaders that would reject a
    // higher requested version are effectively extinct. The device-side floor is enforced separately in
    // VulkanPhysicalDeviceSelector (a device may report a lower ApiVersion than the loader).
    private const uint VulkanApiVersion13 = (1u << 22) | (3u << 12);

    private readonly IAllocator m_allocator;
    private readonly VulkanProcResolver m_procedures;
    private readonly Lock m_syncRoot = new();

    private unsafe delegate* unmanaged[Cdecl]<in VkInstanceCreateInfo, nint, out nint, VkResult> m_createInstance;
    private unsafe delegate* unmanaged[Cdecl]<byte*, uint*, VkExtensionProperties*, VkResult> m_enumerateInstanceExtensionProperties;

    /// <summary>Initializes a new instance of the <see cref="VulkanNativeInstanceApi"/> class.</summary>
    /// <param name="allocator">The unmanaged allocator used to marshal native Vulkan structures.</param>
    /// <param name="procedures">The resolver the instance's command table is resolved and counted through.</param>
    /// <exception cref="ArgumentNullException"><paramref name="allocator"/> or <paramref name="procedures"/> is
    /// <see langword="null"/>.</exception>
    public VulkanNativeInstanceApi(IAllocator allocator, VulkanProcResolver procedures) {
        ArgumentNullException.ThrowIfNull(argument: allocator);
        ArgumentNullException.ThrowIfNull(argument: procedures);

        m_allocator = allocator;
        m_procedures = procedures;
    }

    // The messenger configuration shared by the standalone messenger (vkCreateDebugUtilsMessengerEXT) and the
    // create-info chained into vkCreateInstance's pNext: subscribe to WARNING|ERROR across all message types and
    // route each to OnDebugMessage, which writes it to the writer userData names.
    private static VkDebugUtilsMessengerCreateInfoExt BuildMessengerCreateInfo(nint userData) {
        return new VkDebugUtilsMessengerCreateInfoExt {
            MessageSeverity = DebugMessageSeverityWarning | DebugMessageSeverityError,
            MessageType = DebugMessageTypeAll,
            StructureType = VkStructureTypeDebugUtilsMessengerCreateInfoExt,
            UserCallback = ((nint)((delegate* unmanaged[Cdecl]<uint, uint, VkDebugUtilsMessengerCallbackDataExt*, void*, uint>)(&OnDebugMessage))),
            UserData = userData,
        };
    }
    private unsafe delegate* unmanaged[Cdecl]<in VkInstanceCreateInfo, nint, out nint, VkResult> GetCreateInstance() {
        lock (m_syncRoot) {
            if (m_createInstance is not null) {
                return m_createInstance;
            }
            m_createInstance = ((delegate* unmanaged[Cdecl]<in VkInstanceCreateInfo, nint, out nint, VkResult>)VulkanProcResolver.ResolveExport(functionName: "vkCreateInstance"));
            return m_createInstance;
        }
    }
    private unsafe delegate* unmanaged[Cdecl]<byte*, uint*, VkExtensionProperties*, VkResult> GetEnumerateInstanceExtensionProperties() {
        lock (m_syncRoot) {
            if (m_enumerateInstanceExtensionProperties is not null) {
                return m_enumerateInstanceExtensionProperties;
            }

            m_enumerateInstanceExtensionProperties = ((delegate* unmanaged[Cdecl]<byte*, uint*, VkExtensionProperties*, VkResult>)VulkanProcResolver.ResolveExport(functionName: "vkEnumerateInstanceExtensionProperties"));

            return m_enumerateInstanceExtensionProperties;
        }
    }
    /// <summary>Returns whether a validation-layer message is best-practices advice, whose message identifier the layer
    /// starts with <c>BestPractices</c> (NVIDIA's included, as <c>BestPractices-NVIDIA-…</c>).</summary>
    /// <param name="messageIdName">A pointer to the message's null-terminated UTF-8 identifier, or zero for none.</param>
    /// <returns><see langword="true"/> for a best-practices message.</returns>
    public static bool IsBestPractice(nint messageIdName) => (
        (0 != messageIdName) &&
        MemoryMarshal.CreateReadOnlySpanFromNullTerminated(value: ((byte*)messageIdName)).StartsWith(value: "BestPractices"u8)
    );
    // The VK_EXT_debug_utils callback: it writes each validation message to the instance's writer (userData, through
    // VulkanDebugOutput), or to the engine diagnostic sink when it has none, mirroring the Direct3D 12 info-queue
    // drain, and returns VK_FALSE so the triggering Vulkan call still proceeds.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static uint OnDebugMessage(uint messageSeverity, uint messageTypes, VkDebugUtilsMessengerCallbackDataExt* callbackData, void* userData) {
        if (
            (callbackData is not null) &&
            (0 != callbackData->Message)
        ) {
            // "INFO" is a defensive fallback: the subscription is WARNING|ERROR, so it is unreachable today but
            // keeps the label total if a lower severity is ever subscribed.
            var label = ((messageSeverity >= DebugMessageSeverityError)
                ? "ERROR"
                : ((messageSeverity >= DebugMessageSeverityWarning)
                    ? "WARNING"
                    : "INFO"
            ));

            // The type leads the line so a reader can tell a validation finding from the loader's own general
            // notices, such as a duplicate third-party layer on the machine, which are not about this program, and from
            // the full level's best-practices advice, which the layer raises under its validation type.
            var type = (IsBestPractice(messageIdName: callbackData->MessageIdName)
                ? "best-practices"
                : (((messageTypes & 0x2u) != 0u)
                    ? "validation"
                    : (((messageTypes & 0x4u) != 0u)
                        ? "performance"
                        : "general"
            )));

            EngineDiagnostics.For(source: "Puck.Vulkan", writer: VulkanDebugOutput.Writer(userData: ((nint)userData)))
                ?.WriteLine(value: $"[vulkan-debug] {type} {label}: {Marshal.PtrToStringUTF8(ptr: callbackData->Message)}");
        }

        return 0;
    }
    // Probe the loader's highest supported instance version (vkEnumerateInstanceVersion, Vulkan 1.1+) and request
    // it — the parity-equivalent of the Direct3D 12 path probing feature levels down to the highest the adapter
    // accepts — instead of pinning a fixed version. Floored at the 1.3 the engine's SPIR-V 1.6 kernels need; a
    // pre-1.1 loader (no such export) is effectively extinct, so fall back to 1.3 there too.
    private static uint ProbeApiVersion() {
        try {
            var enumerateInstanceVersion = ((delegate* unmanaged[Cdecl]<uint*, VkResult>)VulkanProcResolver.ResolveOptionalExport(functionName: "vkEnumerateInstanceVersion"));
            uint version;

            if (
                (enumerateInstanceVersion is not null) &&
                (VkResult.Success == enumerateInstanceVersion(&version)) &&
                (version >= VulkanApiVersion13)
            ) {
                return version;
            }
        } catch {
            // A pre-1.1 loader lacks the export (GetExport throws); fall through to the 1.3 floor.
        }

        return VulkanApiVersion13;
    }

    /// <summary>Fills a create chain and links it for <c>vkCreateInstance</c>'s <c>pNext</c> when validation is on: the
    /// validation features, enabling synchronization validation and, at <see cref="GpuValidation.Full"/>, GPU-assisted
    /// validation and the best-practices checks; at that level the layer settings turning on NVIDIA's best practices;
    /// then a messenger create-info, so the layer's messages raised during <c>vkCreateInstance</c> and
    /// <c>vkDestroyInstance</c>, which the standalone messenger cannot see, also reach the console. With validation off
    /// it links nothing.</summary>
    /// <param name="chain">The chain to fill, at an address that stays valid until the create call returns.</param>
    /// <param name="validation">The validation level.</param>
    /// <param name="debugUserData">The <c>pUserData</c> the chained messenger hands its callback: a handle to the writer
    /// its messages go to (<see cref="VulkanDebugOutput"/>), or zero for the process's standard error.</param>
    /// <returns>The chain's head, the validation features; zero when <paramref name="validation"/> is
    /// <see cref="GpuValidation.Off"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="chain"/> is <see langword="null"/>.</exception>
    public static nint LinkCreateChain(VulkanInstanceCreateChain* chain, GpuValidation validation, nint debugUserData) {
        if (null == chain) {
            throw new ArgumentNullException(paramName: nameof(chain));
        }

        if (validation == GpuValidation.Off) {
            return 0;
        }

        var full = (validation == GpuValidation.Full);

        chain->EnabledFeature = VulkanInstanceCreateChain.SynchronizationValidation;
        chain->SecondEnabledFeature = VulkanInstanceCreateChain.GpuAssistedValidation;
        chain->ThirdEnabledFeature = VulkanInstanceCreateChain.BestPractices;
        chain->True = 1;
        chain->Messenger = BuildMessengerCreateInfo(userData: debugUserData);
        chain->NvidiaBestPractices = new VkLayerSettingExt {
            LayerName = ((nint)Unsafe.AsPointer(value: ref MemoryMarshal.GetReference(span: "VK_LAYER_KHRONOS_validation"u8))),
            SettingName = ((nint)Unsafe.AsPointer(value: ref MemoryMarshal.GetReference(span: "validate_best_practices_nvidia"u8))),
            Type = VulkanInstanceCreateChain.LayerSettingBool32,
            ValueCount = 1,
            Values = ((nint)(&chain->True)),
        };
        chain->LayerSettings = new VkLayerSettingsCreateInfoExt {
            Next = ((nint)(&chain->Messenger)),
            SettingCount = 1,
            Settings = ((nint)(&chain->NvidiaBestPractices)),
            StructureType = VulkanInstanceCreateChain.LayerSettingsStructureType,
        };
        chain->ValidationFeatures = new VkValidationFeaturesExt {
            EnabledValidationFeatureCount = (full ? 3U : 1U),
            EnabledValidationFeatures = ((nint)(&chain->EnabledFeature)),
            Next = (full ? ((nint)(&chain->LayerSettings)) : ((nint)(&chain->Messenger))),
            StructureType = VulkanInstanceCreateChain.ValidationFeaturesStructureType,
        };

        return ((nint)(&chain->ValidationFeatures));
    }
    /// <inheritdoc/>
    public nint CreateDebugMessenger(VulkanInstanceCommands instance, nint userData) {
        if (instance is null) {
            return 0;
        }

        var createMessenger = instance.CreateDebugUtilsMessengerExt;

        // Best-effort: the entry point is absent unless VK_EXT_debug_utils is enabled and supported.
        if (createMessenger is null) {
            return 0;
        }

        var createInfo = BuildMessengerCreateInfo(userData: userData);

        return ((VkResult.Success == createMessenger(
            instance.Handle,
            in createInfo,
            0,
            out var messengerHandle
        ))
            ? messengerHandle
            : 0
        );
    }
    /// <inheritdoc/>
    public VkResult CreateInstance(VulkanInstanceCreateRequest request, out VulkanInstanceCommands? instance) {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ApplicationName);

        instance = null;

        using var applicationName = Utf8StringScope.Create(value: request.ApplicationName);
        using var engineName = Utf8StringScope.Create(value: "Puck");
        using var extensionNames = Utf8StringArray.Create(
            allocator: m_allocator,
            values: request.ExtensionNames
        );
        using var layerNames = Utf8StringArray.Create(
            allocator: m_allocator,
            values: request.LayerNames
        );

        var appInfo = new VkApplicationInfo {
            ApiVersion = ProbeApiVersion(),
            ApplicationName = applicationName.Pointer,
            EngineName = engineName.Pointer,
            StructureType = VkStructureTypeApplicationInfo,
        };

        // The local stays in scope through the synchronous create call below, so its address is valid for the chain.
        VulkanInstanceCreateChain chain = default;
        var createInfo = new VkInstanceCreateInfo {
            ApplicationInfo = m_allocator.Alloc(size: Marshal.SizeOf<VkApplicationInfo>()),
            EnabledExtensionCount = checked((uint)request.ExtensionNames.Count),
            EnabledExtensionNames = extensionNames.Pointer,
            EnabledLayerCount = checked((uint)request.LayerNames.Count),
            EnabledLayerNames = layerNames.Pointer,
            Next = LinkCreateChain(
                chain: &chain,
                debugUserData: request.DebugUserData,
                validation: request.Validation
            ),
            StructureType = VkStructureTypeInstanceCreateInfo,
        };

        try {
            Marshal.StructureToPtr(
                fDeleteOld: false,
                ptr: createInfo.ApplicationInfo,
                structure: appInfo
            );
            var createInstance = GetCreateInstance();

            var result = createInstance(
                in createInfo,
                0,
                out var instanceHandle
            );

            if (
                (VkResult.Success == result) &&
                (0 != instanceHandle)
            ) {
                try {
                    instance = new VulkanInstanceCommands(
                        instanceHandle: instanceHandle,
                        procedures: m_procedures
                    );
                } catch {
                    DestroyUnresolvedInstance(instanceHandle: instanceHandle);

                    throw;
                }
            }

            return result;
        } finally {
            if (0 != createInfo.ApplicationInfo) {
                m_allocator.Free(ptr: createInfo.ApplicationInfo);
            }
        }
    }
    /// <inheritdoc/>
    public void DestroyDebugMessenger(VulkanInstanceCommands instance, nint messengerHandle) {
        if (
            (instance is null) ||
            (instance.DestroyDebugUtilsMessengerExt is null)
        ) {
            return;
        }

        instance.Destroy(
            destroy: instance.DestroyDebugUtilsMessengerExt,
            handle: messengerHandle
        );
    }
    /// <inheritdoc/>
    public void DestroyInstance(VulkanInstanceCommands instance) {
        if (instance is null) {
            return;
        }

        instance.DestroyInstance(
            instance.Handle,
            0
        );
    }
    /// <inheritdoc/>
    public bool HasInstanceExtension(string extensionName, string? layerName) {
        ArgumentException.ThrowIfNullOrEmpty(argument: extensionName);

        var enumerate = GetEnumerateInstanceExtensionProperties();

        if (enumerate is null) {
            return false;
        }

        using var layer = ((layerName is null)
            ? null
            : Utf8StringScope.Create(value: layerName));
        var layerPointer = ((byte*)(layer?.Pointer ?? 0));
        var count = 0U;

        if (
            (VkResult.Success != enumerate(
            layerPointer,
            &count,
            null
        )) ||
            (0 == count)
        ) {
            return false;
        }

        var properties = new VkExtensionProperties[count];

        fixed (VkExtensionProperties* propertiesPointer = properties) {
            // A second enumeration can legitimately return Incomplete if the list grew between calls; the entries
            // that were written are still valid.
            var result = enumerate(
                layerPointer,
                &count,
                propertiesPointer
            );

            if (
                (VkResult.Success != result) &&
                (VkResult.Incomplete != result)
            ) {
                return false;
            }

            for (var index = 0; (index < count); index++) {
                if (string.Equals(
                    a: Marshal.PtrToStringUTF8(ptr: ((nint)propertiesPointer[index].ExtensionName)),
                    b: extensionName,
                    comparisonType: StringComparison.Ordinal
                )) {
                    return true;
                }
            }
        }

        return false;
    }

    // An instance whose command table could not be built is still a live VkInstance; destroy it before the failure
    // propagates, resolving vkDestroyInstance alone because no table exists to hold it.
    private unsafe void DestroyUnresolvedInstance(nint instanceHandle) {
        var destroyInstance = ((delegate* unmanaged[Cdecl]<nint, nint, void>)m_procedures.ResolveOptionalInstanceProc(
            functionName: "vkDestroyInstance"u8,
            instanceHandle: instanceHandle
        ));

        if (null != destroyInstance) {
            destroyInstance(
                instanceHandle,
                0
            );
        }
    }

    private sealed class Utf8StringScope : IDisposable {
        private Utf8StringScope(nint pointer) {
            Pointer = pointer;
        }

        public nint Pointer { get; }

        public static Utf8StringScope Create(string value) {
            return new Utf8StringScope(pointer: Marshal.StringToCoTaskMemUTF8(s: value));
        }
        public void Dispose() {
            if (0 != Pointer) {
                Marshal.FreeCoTaskMem(ptr: Pointer);
            }
        }
    }
}
