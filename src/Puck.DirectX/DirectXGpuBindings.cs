using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.DirectX.Interop;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.Graphics.Dxgi.Common;
using static Puck.DirectX.DirectXConstants;

namespace Puck.DirectX;

/// <summary>
/// Implements <see cref="IGpuBindings"/> for Direct3D 12 over the device's two shader-visible descriptor heaps
/// (<see cref="DirectXShaderVisibleHeaps"/>), which it creates when its device context brings a device up
/// (<see cref="CreateDeviceHeaps"/>) and releases when the context releases the device (<see cref="ReleaseDeviceHeaps"/>),
/// so a recreated device gets a fresh pair. Each <see cref="CreatePool"/> admits one range of the view heap, and one of
/// the sampler heap for a pool holding samplers, through the device's <see cref="GpuDescriptorHeapBudget"/> and
/// <see cref="DestroyPool"/> returns them; <see cref="AllocateSet"/> bump-allocates each set's region inside its pool's
/// ranges (advancing a per-pool cursor by the layout's slot count and bounds-checking against the range), so several
/// sets share one pool like a Vulkan descriptor pool, and each set's handle is the pool's, freed by
/// <see cref="DestroyPool"/>. A pipeline created without a layout description reads its samplers as static samplers in
/// its root signature; a group's set holds its samplers as descriptors in its pool's sampler range, which
/// <see cref="WriteSampler"/> creates from the filter the sampler's handle names. A sampler is only that filter, so
/// <see cref="CreateSampler"/> returns a non-zero value naming it and <see cref="DestroySampler"/> is a no-op.
/// </summary>
/// <param name="deviceContext">The device context whose current device creates every heap and view.</param>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe class DirectXGpuBindings(DirectXDeviceContext deviceContext) : IGpuBindings {
    /// <inheritdoc/>
    public ulong MaxConstantBufferBytes => GpuDeviceCapabilities.DirectXConstantBufferBytes;
    /// <inheritdoc/>
    /// <remarks>A raw or structured view counts its elements in a <c>UINT</c>, so Direct3D 12 states no limit narrower
    /// than the most a region's uint words address.</remarks>
    public ulong MaxStorageBufferBytes => uint.MaxValue;

    private const nint LinearSampler = 1;
    private const nint NearestSampler = 2;

    private DirectXShaderVisibleHeaps? m_heaps;
    private long m_liveHandles;
    private long m_shaderVisibleHeapsCreated;

    /// <summary>Gets the current device's shader-visible heaps, creating the device first when it does not exist yet.</summary>
    /// <exception cref="GpuDeviceUnavailableException">No device could be created.</exception>
    public DirectXShaderVisibleHeaps Heaps {
        get {
            _ = deviceContext.Device;

            return (m_heaps ?? throw new InvalidOperationException(message: "The Direct3D 12 device was brought up without its shader-visible descriptor heaps."));
        }
    }
    // Root signatures use volatile descriptor tables. Their GPU addresses belong to this set
    // for its lifetime. A later set can have the same handle, even in the same heap.
    /// <inheritdoc/>
    public Puck.Abstractions.Collections.ReferenceRevision CommandPublication(nint descriptorSetHandle) =>
        new(GCHandle.FromIntPtr(descriptorSetHandle).Target, 0);

    /// <inheritdoc/>
    /// <remarks>The current device's heaps' <see cref="GpuDescriptorHeapBudget.ReleaseRevision"/>, or zero while no device
    /// is up.</remarks>
    public long HeapReleaseRevision => (m_heaps?.Budget.ReleaseRevision ?? 0L);
    /// <summary>Gets the <see cref="GCHandle"/>s this instance holds now, one per pool and one per set allocated from a
    /// pool not yet destroyed.</summary>
    public long LiveHandles => Interlocked.Read(location: ref m_liveHandles);
    /// <summary>Gets the shader-visible descriptor heaps created on this instance's devices over its life: two per
    /// device brought up, its <see cref="DirectXShaderVisibleHeaps"/> pair, and no other, since no owner creates one of
    /// its own.</summary>
    public long ShaderVisibleHeapsCreated => Interlocked.Read(location: ref m_shaderVisibleHeapsCreated);

    /// <summary>Returns the sampler descriptor a group's sampler is: clamp-to-edge addressing on every axis, no comparison,
    /// no anisotropy and the full mip range, with the filter the sampler names. It is the sampler a pipeline created
    /// without a layout description states as a static sampler.</summary>
    /// <param name="filter">The sampler's filter.</param>
    /// <returns>The sampler description.</returns>
    public static D3D12_SAMPLER_DESC ClampSampler(GpuSamplerFilter filter) => new() {
        AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
        AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
        AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
        ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_NEVER,
        Filter = ((filter == GpuSamplerFilter.Nearest)
            ? D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_POINT
            : D3D12_FILTER.D3D12_FILTER_MIN_MAG_LINEAR_MIP_POINT),
        MaxAnisotropy = 1,
        MaxLOD = float.MaxValue,
        MinLOD = 0f,
        MipLODBias = 0f,
    };
    /// <summary>Creates the shader-visible heaps of a device just brought up, at the sizes its capabilities report.
    /// Its context calls it once per device, before any pool is created on it.</summary>
    /// <param name="device">The device.</param>
    /// <param name="capabilities">The device's capability report.</param>
    /// <exception cref="InvalidOperationException">The previous device's heaps were not released.</exception>
    public void CreateDeviceHeaps(ID3D12Device* device, GpuDeviceCapabilities capabilities) {
        if (m_heaps is not null) {
            throw new InvalidOperationException(message: "The previous device's shader-visible descriptor heaps are still held.");
        }

        m_heaps = DirectXShaderVisibleHeaps.Create(
            capabilities: capabilities,
            device: device,
            memory: deviceContext.Memory,
            shaderVisibleHeapsCreated: ref m_shaderVisibleHeapsCreated
        );
    }
    /// <summary>Releases the current device's heaps and ends their memory entries, before the device itself is
    /// released. Pools still held afterwards return nothing when destroyed. Does nothing when no heaps are held.</summary>
    public void ReleaseDeviceHeaps() {
        var heaps = m_heaps;

        m_heaps = null;
        heaps?.Dispose();
    }
    /// <inheritdoc/>
    /// <remarks>A group's layout handle (<see cref="IGpuComputePipeline.GroupLayoutHandles"/>) takes a region of the
    /// pool's view range as long as the group's view table and a region of its sampler range as long as its sampler
    /// table, so a group's samplers live in the device's sampler heap.</remarks>
    public nint AllocateSet(nint poolHandle, nint descriptorSetLayoutHandle, in GpuObjectName name) {
        var pool = ((DirectXDescriptorPool)GCHandle.FromIntPtr(value: poolHandle).Target!);
        var set = ((GCHandle.FromIntPtr(value: descriptorSetLayoutHandle).Target is DirectXGroupLayout group)
            ? PlaceGroupSet(
                group: group,
                pool: pool
            )
            : PlaceSet(
                layout: ((DirectXPipelineLayout)GCHandle.FromIntPtr(value: descriptorSetLayoutHandle).Target!),
                pool: pool
            ));
        var handle = GCHandle.ToIntPtr(value: GCHandle.Alloc(value: set));

        lock (pool.SetHandles) {
            pool.SetHandles.Add(item: handle);
        }

        _ = Interlocked.Increment(location: ref m_liveHandles);

        return handle;
    }

    private static DirectXDescriptorSet PlaceSet(DirectXDescriptorPool pool, DirectXPipelineLayout layout) {

        var offset = pool.NextOffset;
        var slotCount = layout.DescriptorSlotCount;

        if ((offset + slotCount) > pool.Capacity) {
            throw new InvalidOperationException(message: $"The descriptor pool (capacity {pool.Capacity}) cannot fit another {slotCount}-slot set at offset {offset}.");
        }

        pool.NextOffset = (offset + slotCount);

        return new DirectXDescriptorSet {
            CpuBase = (pool.CpuBase + (((nuint)offset) * pool.DescriptorSize)),
            DescriptorSize = pool.DescriptorSize,
            GpuBase = (pool.GpuBase + (((ulong)offset) * pool.DescriptorSize)),
            SlotByBinding = layout.SlotByBinding,
            Views = new nint[slotCount],
        };
    }
    private static DirectXDescriptorSet PlaceGroupSet(DirectXDescriptorPool pool, DirectXGroupLayout group) {
        var offset = pool.NextOffset;
        var samplerOffset = pool.SamplerNextOffset;

        if (
            ((offset + group.ViewSlotCount) > pool.Capacity) ||
            ((samplerOffset + group.SamplerSlotCount) > pool.SamplerCapacity)
        ) {
            throw new InvalidOperationException(message: $"The descriptor pool (capacity {pool.Capacity} views and {pool.SamplerCapacity} samplers) cannot fit group {group.Ordinal}'s set of {group.ViewSlotCount} views and {group.SamplerSlotCount} samplers at offsets {offset} and {samplerOffset}.");
        }

        pool.NextOffset = (offset + group.ViewSlotCount);
        pool.SamplerNextOffset = (samplerOffset + group.SamplerSlotCount);

        return new DirectXDescriptorSet {
            CpuBase = (pool.CpuBase + (((nuint)offset) * pool.DescriptorSize)),
            DescriptorSize = pool.DescriptorSize,
            GpuBase = (pool.GpuBase + (((ulong)offset) * pool.DescriptorSize)),
            Group = group,
            SamplerCpuBase = (pool.SamplerCpuBase + (((nuint)samplerOffset) * pool.SamplerDescriptorSize)),
            SamplerDescriptorSize = pool.SamplerDescriptorSize,
            SamplerGpuBase = (pool.SamplerGpuBase + (((ulong)samplerOffset) * pool.SamplerDescriptorSize)),
            SlotByBinding = group.SlotByBinding,
            Views = new nint[group.ViewSlotCount],
        };
    }
    // The set a group write lands in, refused by name unless it is a set of a group declaring the binding as the kind
    // written: a view and a sampler live in different tables, so a write of the wrong kind would corrupt the other.
    private static DirectXDescriptorSet GroupSetFor(nint descriptorSetHandle, uint binding, GpuBindingKind kind) {
        var set = ((DirectXDescriptorSet)GCHandle.FromIntPtr(value: descriptorSetHandle).Target!);

        if (set.Group is not { } group) {
            throw new InvalidOperationException(message: $"A {kind} descriptor is written only into a group's set; this set belongs to a pipeline created without a layout description.");
        }

        if (
            (binding >= group.KindByBinding.Count) ||
            (group.KindByBinding[((int)binding)] != kind)
        ) {
            throw new InvalidOperationException(message: $"Group {group.Ordinal} declares no {kind} at binding {binding}.");
        }

        return set;
    }
    // The image view a descriptor write names, refused by name when the handle is zero or the view it named has been
    // destroyed: a destroyed image releases its handle, which then names no view, even after its slot is reused.
    private static DirectXImageView ImageViewOf(nint imageViewHandle) {
        if (imageViewHandle == 0) {
            throw new InvalidOperationException(message: "An image descriptor write names no image view (handle 0).");
        }

        return (DirectXImageViews.Resolve(handle: imageViewHandle) ?? throw new ObjectDisposedException(
            objectName: nameof(DirectXImageView),
            message: $"An image descriptor write names image view 0x{imageViewHandle:X}, which has been destroyed."
        ));
    }
    // Whether a set's slot already holds the live image view a write names (DirectXDescriptorSet.Views).
    private static bool Holds(DirectXDescriptorSet set, uint slot, nint imageViewHandle) =>
        ((set.Views[slot] == imageViewHandle) && (DirectXImageViews.Resolve(handle: imageViewHandle) is not null));
    private static D3D12_CPU_DESCRIPTOR_HANDLE ViewSlot(DirectXDescriptorSet set, uint binding, uint arrayElement) => new() {
        ptr = (set.CpuBase + ((nuint)((set.SlotByBinding[binding] + arrayElement) * set.DescriptorSize))),
    };
    // A two-dimensional texture's shader resource view over every mip level the texture has: the one view a combined
    // image sampler and a sampled image both read. A depth image created without Sampled keeps its depth format, which no
    // shader resource view takes; creating one removes the device, so the write is refused by name instead.
    private void CreateTextureView(D3D12_CPU_DESCRIPTOR_HANDLE destination, nint imageViewHandle) {
        var device = ((ID3D12Device*)deviceContext.Device.Handle);
        var imageView = ImageViewOf(imageViewHandle: imageViewHandle);

        if (imageView.Format is DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT or DXGI_FORMAT.DXGI_FORMAT_D16_UNORM or DXGI_FORMAT.DXGI_FORMAT_D24_UNORM_S8_UINT or DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT_S8X24_UINT) {
            throw new InvalidOperationException(message: $"A sampled image descriptor names image view 0x{imageViewHandle:X}, a {imageView.Format} depth image created without GpuImageUsage.Sampled.");
        }
        var srvDesc = new D3D12_SHADER_RESOURCE_VIEW_DESC {
            Format = imageView.Format,
            Shader4ComponentMapping = DefaultShader4ComponentMapping,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
        };

        srvDesc.Anonymous.Texture2D = new D3D12_TEX2D_SRV {
            // All the levels from MostDetailedMip down (the SRV's -1).
            MipLevels = uint.MaxValue,
            MostDetailedMip = 0,
            PlaneSlice = 0,
            ResourceMinLODClamp = 0f,
        };

        device->CreateShaderResourceView(
            DestDescriptor: destination,
            pDesc: &srvDesc,
            pResource: ((ID3D12Resource*)imageView.ResourceHandle)
        );
    }

    /// <inheritdoc/>
    public bool CanAdmit(string owner, IReadOnlyList<GpuDescriptorPoolSizes> pools, out string refusal) =>
        Heaps.CanAdmit(
            owner: owner,
            pools: pools,
            refusal: out refusal
        );
    /// <inheritdoc/>
    public nint CreatePool(in GpuDescriptorPoolSizes sizes, in GpuObjectName name) {
        var handle = GCHandle.ToIntPtr(value: GCHandle.Alloc(value: Heaps.AllocatePool(sizes: in sizes)));

        _ = Interlocked.Increment(location: ref m_liveHandles);

        return handle;
    }
    /// <inheritdoc/>
    /// <remarks>The handle names the filter and holds nothing: a pipeline created without a layout description bakes
    /// its filter into a static sampler (the factory's <c>samplerFilter</c>), and <see cref="WriteSampler"/> creates a
    /// group's sampler descriptor from it.</remarks>
    public nint CreateSampler(GpuSamplerFilter filter = GpuSamplerFilter.Linear) => ((filter == GpuSamplerFilter.Nearest)
        ? NearestSampler
        : LinearSampler);
    /// <inheritdoc/>
    public void DestroyPool(nint poolHandle) {
        if (0 == poolHandle) {
            return;
        }

        var gcHandle = GCHandle.FromIntPtr(value: poolHandle);
        var pool = ((DirectXDescriptorPool)gcHandle.Target!);

        pool.Heaps?.ReleasePool(pool: pool);

        lock (pool.SetHandles) {
            foreach (var set in pool.SetHandles) {
                GCHandle.FromIntPtr(value: set).Free();
            }

            _ = Interlocked.Add(
                location1: ref m_liveHandles,
                value: -pool.SetHandles.Count
            );
            pool.SetHandles.Clear();
        }

        gcHandle.Free();
        _ = Interlocked.Decrement(location: ref m_liveHandles);
    }
    /// <inheritdoc/>
    public void DestroySampler(nint samplerHandle) { }
    /// <inheritdoc/>
    public void WriteConstantBuffer(nint descriptorSetHandle, uint binding, uint arrayElement, nint bufferHandle, ulong bufferSize) {
        IGpuBindings.RequireConstantBufferSize(bufferSize: bufferSize, maximumBytes: MaxConstantBufferBytes);

        var set = GroupSetFor(
            binding: binding,
            descriptorSetHandle: descriptorSetHandle,
            kind: GpuBindingKind.ConstantBuffer
        );
        var device = ((ID3D12Device*)deviceContext.Device.Handle);
        var cbvDesc = new D3D12_CONSTANT_BUFFER_VIEW_DESC {
            BufferLocation = ((ID3D12Resource*)bufferHandle)->GetGPUVirtualAddress(),
            SizeInBytes = checked(((uint)bufferSize)),
        };

        device->CreateConstantBufferView(
            DestDescriptor: ViewSlot(
                arrayElement: arrayElement,
                binding: binding,
                set: set
            ),
            pDesc: &cbvDesc
        );
        set.Views[(set.SlotByBinding[binding] + arrayElement)] = 0;
    }
    /// <inheritdoc/>
    /// <remarks>A write of the live view the slot already holds creates nothing.</remarks>
    public void WriteSampledImage(nint descriptorSetHandle, uint binding, uint arrayElement, nint imageViewHandle) {
        var set = GroupSetFor(
            binding: binding,
            descriptorSetHandle: descriptorSetHandle,
            kind: GpuBindingKind.SampledImage
        );
        var slot = (set.SlotByBinding[binding] + arrayElement);

        if (Holds(imageViewHandle: imageViewHandle, set: set, slot: slot)) {
            return;
        }

        CreateTextureView(
            destination: ViewSlot(
                arrayElement: arrayElement,
                binding: binding,
                set: set
            ),
            imageViewHandle: imageViewHandle
        );
        set.Views[slot] = imageViewHandle;
    }
    /// <inheritdoc/>
    /// <remarks>The descriptor is created in the set's sampler table, a range of the device's sampler heap, with the
    /// filter the handle names and clamp-to-edge addressing: the sampler a pipeline created without a layout description
    /// states as a static sampler.</remarks>
    public void WriteSampler(nint descriptorSetHandle, uint binding, uint arrayElement, nint samplerHandle) {
        var set = GroupSetFor(
            binding: binding,
            descriptorSetHandle: descriptorSetHandle,
            kind: GpuBindingKind.Sampler
        );
        var device = ((ID3D12Device*)deviceContext.Device.Handle);
        var samplerDesc = ClampSampler(filter: ((samplerHandle == NearestSampler)
            ? GpuSamplerFilter.Nearest
            : GpuSamplerFilter.Linear));

        device->CreateSampler(
            DestDescriptor: new D3D12_CPU_DESCRIPTOR_HANDLE {
                ptr = (set.SamplerCpuBase + ((nuint)((set.SlotByBinding[binding] + arrayElement) * set.SamplerDescriptorSize))),
            },
            pDesc: &samplerDesc
        );
    }
    /// <inheritdoc/>
    /// <remarks>A raw view (a zero <paramref name="elementStride"/>) is <c>R32_TYPELESS</c> with the RAW flag over
    /// 4-byte words, the only view a <c>ByteAddressBuffer</c> declaration reads. A structured view has an unknown format
    /// and the declared stride, so its element count is right for a buffer smaller than any other stride would
    /// allow; a larger stride over a small buffer is a zero-element view the shader's indexed read page-faults on. A
    /// read-write view is valid only over a default-heap buffer.</remarks>
    public void WriteBuffer(
        nint descriptorSetHandle,
        uint binding,
        nint bufferHandle,
        ulong bufferSize,
        GpuBindingKind kind,
        uint elementStride,
        uint arrayElement = 0,
        ulong offsetBytes = 0
    ) {
        if (kind is not (GpuBindingKind.ReadOnlyBuffer or GpuBindingKind.ReadWriteBuffer)) {
            throw new ArgumentOutOfRangeException(
                actualValue: kind,
                message: "A buffer write names a read-only or read-write buffer kind.",
                paramName: nameof(kind)
            );
        }

        var device = ((ID3D12Device*)deviceContext.Device.Handle);
        var set = ((DirectXDescriptorSet)GCHandle.FromIntPtr(value: descriptorSetHandle).Target!);
        var slot = (set.SlotByBinding[binding] + arrayElement);
        var cpuHandle = new D3D12_CPU_DESCRIPTOR_HANDLE {
            ptr = (set.CpuBase + ((nuint)(slot * set.DescriptorSize))),
        };

        set.Views[slot] = 0;

        var raw = (0 == elementStride);
        var format = (raw
            ? DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS
            : DXGI_FORMAT.DXGI_FORMAT_UNKNOWN
        );
        var elementBytes = (raw
            ? sizeof(uint)
            : elementStride
        );
        var elements = checked((uint)(bufferSize / elementBytes));
        var firstElement = (offsetBytes / elementBytes);

        if (kind == GpuBindingKind.ReadWriteBuffer) {
            var uavDesc = new D3D12_UNORDERED_ACCESS_VIEW_DESC {
                Format = format,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER,
            };

            uavDesc.Anonymous.Buffer = new D3D12_BUFFER_UAV {
                CounterOffsetInBytes = 0,
                FirstElement = firstElement,
                Flags = (raw
                    ? D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW
                    : D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE
                ),
                NumElements = elements,
                StructureByteStride = elementStride,
            };

            device->CreateUnorderedAccessView(
                DestDescriptor: cpuHandle,
                pCounterResource: ((ID3D12Resource*)null),
                pDesc: &uavDesc,
                pResource: ((ID3D12Resource*)bufferHandle)
            );

            return;
        }

        var srvDesc = new D3D12_SHADER_RESOURCE_VIEW_DESC {
            Format = format,
            Shader4ComponentMapping = DefaultShader4ComponentMapping,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER,
        };

        srvDesc.Anonymous.Buffer = new D3D12_BUFFER_SRV {
            FirstElement = firstElement,
            Flags = (raw
                ? D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_RAW
                : D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_NONE
            ),
            NumElements = elements,
            StructureByteStride = elementStride,
        };

        device->CreateShaderResourceView(
            DestDescriptor: cpuHandle,
            pDesc: &srvDesc,
            pResource: ((ID3D12Resource*)bufferHandle)
        );
    }
    /// <summary>Writes a top-level acceleration structure's shader resource view into a group's set: a
    /// <see cref="GpuBindingKind.AccelerationStructure"/> binding (<see cref="DirectXGpuAccelerationStructures.WriteDescriptor"/>).
    /// The view names no resource, only the structure's address.</summary>
    /// <param name="descriptorSetHandle">The set.</param>
    /// <param name="binding">The binding.</param>
    /// <param name="address">The structure's virtual address.</param>
    public void WriteAccelerationStructure(nint descriptorSetHandle, uint binding, ulong address) {
        var set = ((DirectXDescriptorSet)GCHandle.FromIntPtr(value: descriptorSetHandle).Target!);
        var slot = set.SlotByBinding[binding];
        var cpuHandle = new D3D12_CPU_DESCRIPTOR_HANDLE {
            ptr = (set.CpuBase + ((nuint)(slot * set.DescriptorSize))),
        };
        var srvDesc = new D3D12_SHADER_RESOURCE_VIEW_DESC {
            Format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
            Shader4ComponentMapping = DefaultShader4ComponentMapping,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_RAYTRACING_ACCELERATION_STRUCTURE,
        };

        set.Views[slot] = 0;
        srvDesc.Anonymous.RaytracingAccelerationStructure = new D3D12_RAYTRACING_ACCELERATION_STRUCTURE_SRV { Location = address };
        ((ID3D12Device*)deviceContext.Device.Handle)->CreateShaderResourceView(
            DestDescriptor: cpuHandle,
            pDesc: &srvDesc,
            pResource: ((ID3D12Resource*)null)
        );
    }
    /// <inheritdoc/>
    /// <remarks>A write of the live view the slot already holds creates nothing.</remarks>
    public void WriteStorageImage(
        nint descriptorSetHandle,
        uint binding,
        uint arrayElement,
        nint imageViewHandle
    ) {
        var set = ((DirectXDescriptorSet)GCHandle.FromIntPtr(value: descriptorSetHandle).Target!);
        var slotIndex = (set.SlotByBinding[binding] + arrayElement);

        if (Holds(imageViewHandle: imageViewHandle, set: set, slot: slotIndex)) {
            return;
        }

        var device = ((ID3D12Device*)deviceContext.Device.Handle);
        var imageView = ImageViewOf(imageViewHandle: imageViewHandle);
        var cpuHandle = new D3D12_CPU_DESCRIPTOR_HANDLE {
            ptr = (set.CpuBase + ((nuint)(slotIndex * set.DescriptorSize))),
        };
        var uavDesc = new D3D12_UNORDERED_ACCESS_VIEW_DESC {
            Format = imageView.Format,
            ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D,
        };

        uavDesc.Anonymous.Texture2D = new D3D12_TEX2D_UAV {
            MipSlice = 0,
            PlaneSlice = 0,
        };

        device->CreateUnorderedAccessView(
            DestDescriptor: cpuHandle,
            pCounterResource: null,
            pDesc: &uavDesc,
            pResource: ((ID3D12Resource*)imageView.ResourceHandle)
        );
        set.Views[slotIndex] = imageViewHandle;
    }

}
