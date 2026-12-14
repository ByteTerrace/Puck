using System.Buffers.Binary;
using Puck.Abstractions;
using Puck.Vulkan.Bindings;

namespace Puck.Vulkan.Interop;

/// <summary>
/// One logical device's <c>VkPipelineCache</c>, seeded from the device's <see cref="GpuPipelineCacheFile"/>, passed to
/// every compute and graphics pipeline creation on the device, and written back by the file in the background once
/// creations go quiet, and on disposal. Created without the externally-synchronized flag, so the driver synchronizes it
/// internally and pipelines may be created on several threads at once; reading the cache's data still never runs beside
/// a creation (<see cref="Enter"/>): a cold boot that read it while other threads created pipelines through it faulted
/// inside <c>vkGetPipelineCacheData</c> on NVIDIA's driver under the validation layer. A background read does not wait
/// for the creations in flight, because a reader waiting on them makes every later creation queue behind it for as long
/// as the earlier ones compile: it takes the cache only when no creation holds it, and otherwise defers its write to the
/// file's next quiet period. A creation therefore waits at most for one read already under way. The closing read waits,
/// since no creation follows it. The file owns where the cache lives and when it is written; this type owns only the
/// native cache and the header check.
/// <para>
/// A file is loaded only when its header names this device: header version one, the device's vendor and device IDs
/// and its pipeline-cache UUID (<see cref="GpuDeviceIdentity.PipelineCacheUuid"/>). A file that fails that check, or
/// that the driver refuses, is reported by name and the cache starts empty. A cache the driver cannot create at all
/// leaves <see cref="Handle"/> zero, and pipelines are then created uncached: the cache never stops a device.
/// </para>
/// </summary>
public sealed unsafe class VulkanPipelineCache : IDisposable {
    // VK_UUID_SIZE: the length of pipelineCacheUUID.
    private const int UuidLength = 16;
    // VkPipelineCacheHeaderVersionOne: headerSize, headerVersion, vendorID, deviceID (four uint32) + pipelineCacheUUID.
    private const int HeaderLength = ((sizeof(uint) * 4) + UuidLength);
    private const uint HeaderVersionOne = 1u;
    private const uint StructureTypePipelineCacheCreateInfo = 17u;

    private readonly VulkanDeviceCommands m_device;
    private readonly GpuPipelineCacheFile m_file;

    private readonly Lock m_gate = new();
    // Creations through the cache share it; reading its data holds it alone.
    private readonly ReaderWriterLockSlim m_use = new(recursionPolicy: LockRecursionPolicy.NoRecursion);

    private bool m_disposed;

    private VulkanPipelineCache(VulkanDeviceCommands device, nint handle, GpuPipelineCacheFile file) {
        Handle = handle;
        m_device = device;
        m_file = file;
    }

    /// <summary>Gets the native <c>VkPipelineCache</c> handle, or zero when the driver could not create one.</summary>
    public nint Handle { get; }

    private static nint CreateHandle(VulkanDeviceCommands device, ReadOnlySpan<byte> data, out VkResult result) {
        fixed (byte* initialData = data) {
            var createInfo = new VkPipelineCacheCreateInfo {
                InitialDataSize = ((nuint)data.Length),
                PInitialData = ((nint)initialData),
                SType = StructureTypePipelineCacheCreateInfo,
            };

            result = device.CreatePipelineCache(
                device.Handle,
                in createInfo,
                0,
                out var handle
            );

            return (result.IsSuccess()
                ? handle
                : 0
            );
        }
    }
    // Why a cache file's header does not describe this device, or null when it does.
    private static string? Refuse(ReadOnlySpan<byte> data, GpuDeviceIdentity identity) {
        if (data.Length < HeaderLength) {
            return $"{data.Length} bytes is shorter than the {HeaderLength}-byte cache header";
        }

        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(source: data);

        if ((headerSize < HeaderLength) || (headerSize > ((uint)data.Length))) {
            return $"its header claims {headerSize} bytes";
        }

        var headerVersion = BinaryPrimitives.ReadUInt32LittleEndian(source: data[sizeof(uint)..]);

        if (headerVersion != HeaderVersionOne) {
            return $"its header version is {headerVersion}, not {HeaderVersionOne}";
        }

        var vendorId = BinaryPrimitives.ReadUInt32LittleEndian(source: data[(sizeof(uint) * 2)..]);
        var deviceId = BinaryPrimitives.ReadUInt32LittleEndian(source: data[(sizeof(uint) * 3)..]);

        if ((vendorId != identity.VendorId) || (deviceId != identity.DeviceId)) {
            return $"it was written for device {vendorId:x4}:{deviceId:x4}, not {identity.VendorId:x4}:{identity.DeviceId:x4}";
        }

        if (!string.Equals(
            a: Convert.ToHexStringLower(bytes: data.Slice(
                length: UuidLength,
                start: (sizeof(uint) * 4)
            )),
            b: identity.PipelineCacheUuid,
            comparisonType: StringComparison.Ordinal
        )) {
            return "its pipeline-cache UUID differs from the driver's";
        }

        return null;
    }
    // The cache's current data, or empty when the driver could not return it (reported), read while no creation runs;
    // null when a creation is in flight and the caller may not wait for it.
    private static ReadOnlyMemory<byte>? Serialize(VulkanPipelineCache cache, bool wait) {
        if (wait) {
            cache.m_use.EnterWriteLock();
        } else if (!cache.m_use.TryEnterWriteLock(millisecondsTimeout: 0)) {
            return null;
        }
        try {
            return SerializeAlone(cache: cache);
        } finally {
            cache.m_use.ExitWriteLock();
        }
    }
    private static ReadOnlyMemory<byte> SerializeAlone(VulkanPipelineCache cache) {
        var device = cache.m_device;
        nuint size = 0;
        var result = device.GetPipelineCacheData(
            device.Handle,
            cache.Handle,
            &size,
            null
        );

        if (result.IsSuccess() && (size > 0)) {
            var data = new byte[size];

            fixed (byte* pointer = data) {
                result = device.GetPipelineCacheData(
                    device.Handle,
                    cache.Handle,
                    &size,
                    pointer
                );
            }

            // VK_INCOMPLETE, a success code, means the cache grew between the two calls; the data written is still a
            // whole, valid cache.
            if (result.IsSuccess()) {
                return data.AsMemory(
                    length: ((int)size),
                    start: 0
                );
            }
        }

        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[pipeline-cache] not written {cache.m_file.Path}: vkGetPipelineCacheData returned {result}");

        return ReadOnlyMemory<byte>.Empty;
    }

    /// <summary>Creates a device's pipeline cache, seeded from its file when the file describes this device.</summary>
    /// <param name="device">The logical device's command table.</param>
    /// <param name="identity">The physical device's identity, whose vendor, device and pipeline-cache UUID a file's
    /// header must match.</param>
    /// <param name="file">The device's cache file.</param>
    /// <returns>The cache; its <see cref="Handle"/> is zero when the driver could not create one.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static VulkanPipelineCache Create(VulkanDeviceCommands device, GpuDeviceIdentity identity, GpuPipelineCacheFile file) {
        ArgumentNullException.ThrowIfNull(argument: device);
        ArgumentNullException.ThrowIfNull(argument: identity);
        ArgumentNullException.ThrowIfNull(argument: file);

        using var input = file.Read();
        ReadOnlySpan<byte> data = input is null ? default : input.GetSpan();

        if ((input is not null) && (Refuse(
            data: data,
            identity: identity
        ) is { } reason)) {
            file.Refuse(reason: reason);
            data = default;
        }

        var handle = CreateHandle(
            data: data,
            device: device,
            result: out var result
        );

        if ((0 == handle) && !data.IsEmpty) {
            file.Refuse(reason: $"vkCreatePipelineCache refused it ({result})");
            handle = CreateHandle(
                data: default,
                device: device,
                result: out result
            );
        }

        if (0 == handle) {
            EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[pipeline-cache] vulkan: vkCreatePipelineCache failed ({result}); pipelines are created uncached");
        }

        var cache = new VulkanPipelineCache(
            device: device,
            file: file,
            handle: handle
        );

        if (0 != handle) {
            file.Attach(serialize: cache.SerializeUnlessDisposed);
        }

        return cache;
    }
    /// <summary>Holds a cache for one pipeline creation through it, which other creations share and a read of its data
    /// waits for.</summary>
    /// <param name="cache">The cache, or <see langword="null"/> for an uncached creation.</param>
    /// <returns>The hold, released by disposing it.</returns>
    public static Use Enter(VulkanPipelineCache? cache) {
        cache?.m_use.EnterReadLock();

        return new Use(cache: cache);
    }
    /// <summary>Counts one pipeline created through this cache.</summary>
    /// <param name="feedback">The driver's report on the creation; a report without the valid bit counts as a miss.</param>
    public void Count(in VkPipelineCreationFeedback feedback) =>
        m_file.Count(cacheHit: feedback.IsCacheHit);
    /// <summary>Writes the cache to its file when a creation owes a write, then destroys it. Call before the device is
    /// destroyed.</summary>
    public void Dispose() {
        // Outside the gate: the write serializes through SerializeUnlessDisposed, which takes it.
        m_file.Close();

        lock (m_gate) {
            if (m_disposed) {
                return;
            }

            m_disposed = true;
            m_device.Destroy(
                destroy: m_device.DestroyPipelineCache,
                handle: Handle
            );
        }
        m_use.Dispose();
    }

    // The cache's data for the file's writer, on whatever thread writes, empty once the cache is destroyed, or null when
    // a creation is in flight and the writer may not wait.
    private ReadOnlyMemory<byte>? SerializeUnlessDisposed(bool wait) {
        lock (m_gate) {
            return (m_disposed ? ReadOnlyMemory<byte>.Empty : Serialize(cache: this, wait: wait));
        }
    }

    /// <summary>One creation's hold on a cache (<see cref="Enter"/>).</summary>
    /// <param name="cache">The held cache, or <see langword="null"/>.</param>
    public readonly struct Use(VulkanPipelineCache? cache) : IDisposable {
        /// <summary>Releases the hold.</summary>
        public void Dispose() => cache?.m_use.ExitReadLock();
    }
}
