using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Puck.Abstractions.Waiting;

namespace Puck.Abstractions.Gpu;

/// <summary>
/// The one door every device-object creation through a device's services passes: each member that calls into the device
/// holds the device for the whole call, through the backend's hold (a <see cref="ReleaseGate"/> the device's release
/// closes), and a creation of a counted <see cref="GpuCreationKind"/> first asks the operator's
/// <see cref="GpuCreationFaults"/>.
/// <para>
/// Invariant: no creation, descriptor write or other device call made through <see cref="IGpuDeviceContext.Services"/>
/// reaches a device its context is releasing, on whatever thread it runs. Enforced here: a backend builds its services
/// through <see cref="Wrap"/> and hands out only the wrapped set, so the backend's own service objects are reachable only
/// behind these holds. A hold is either taken while the device stands, and the device then stands until it is left,
/// or refused (<see cref="DeviceLostException"/> during a recreation), and the call never reaches the device. Where it
/// stops: the objects a creation returns are the backend's own, and a later call on one of them that creates on the
/// device (a mapped buffer's chunk mapping, a command pool's replaced list, a surface import) holds the device itself.
/// </para>
/// </summary>
public static class GpuCreationDoor {
    /// <summary>Returns a set whose members that call into the device hold it for the call: every creating member of the
    /// pipeline, buffer, image, render-pass (render passes and framebuffers), shader-module, command-pool and timestamp
    /// factories, the acceleration structures and the surface-transfer factory, and the bindings' pools, sets, samplers
    /// and descriptor writes. The counted creations among them ask <paramref name="faults"/> first. The recorder, the
    /// queue submitter, the naming and the bindings' admission, limits and destruction are passed through unwrapped.
    /// Objects created are the backend's own, unwrapped. A backend calls this once, where it creates its services.</summary>
    /// <param name="services">The services a backend creates with its device context.</param>
    /// <param name="hold">Holds the context's current device for one call, refusing with
    /// <see cref="DeviceLostException"/> (or <see cref="ObjectDisposedException"/> once the context is disposed) while the
    /// context releases it; the call disposes the hold once, after it returns.</param>
    /// <param name="faults">The host's faults, or <see langword="null"/> when the host arms none.</param>
    /// <returns>The wrapped set.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="hold"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A member of <paramref name="services"/> already passes through a door.</exception>
    public static GpuDeviceServices Wrap(GpuDeviceServices services, Func<ReleaseGate.Hold> hold, GpuCreationFaults? faults) {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(hold);

        return new GpuDeviceServices {
            AccelerationStructures = ((services.AccelerationStructures is { } structures) ? new DoorAccelerationStructures(faults: faults, hold: hold, inner: Guard(instance: structures)) : null),
            Bindings = new DoorBindings(faults: faults, hold: hold, inner: Guard(instance: services.Bindings)),
            BufferFactory = new DoorBufferFactory(faults: faults, hold: hold, inner: Guard(instance: services.BufferFactory)),
            CommandPoolFactory = new DoorCommandPoolFactory(faults: faults, hold: hold, inner: Guard(instance: services.CommandPoolFactory)),
            Faults = faults,
            Naming = services.Naming,
            ImageFactory = new DoorImageFactory(faults: faults, hold: hold, inner: Guard(instance: services.ImageFactory)),
            PipelineFactory = new DoorPipelineFactory(faults: faults, hold: hold, inner: Guard(instance: services.PipelineFactory)),
            Retirement = services.Retirement,
            QueueSubmitter = services.QueueSubmitter,
            Recorder = services.Recorder,
            RenderPassFactory = new DoorRenderPassFactory(faults: faults, hold: hold, inner: Guard(instance: services.RenderPassFactory)),
            ShaderModuleFactory = new DoorShaderModuleFactory(faults: faults, hold: hold, inner: Guard(instance: services.ShaderModuleFactory)),
            TimestampFactory = ((services.TimestampFactory is { } timestamps) ? new DoorTimestampFactory(faults: faults, hold: hold, inner: Guard(instance: timestamps)) : null),
            SurfaceTransferFactory = new DoorSurfaceTransferFactory(faults: faults, hold: hold, inner: Guard(instance: services.SurfaceTransferFactory)),
        };
    }

    // Refuses a service that already passes through a door, whose creations would be counted twice.
    private static T Guard<T>(T instance, [CallerArgumentExpression(parameterName: nameof(instance))] string? paramName = null) where T : class {
        ArgumentNullException.ThrowIfNull(
            argument: instance,
            paramName: paramName
        );

        if (instance is CreationDoorMember) {
            throw new ArgumentException(
                message: "The service already passes through a creation door; wrapping it again would count every creation twice.",
                paramName: paramName
            );
        }

        return instance;
    }
}

// The one shape every member of the door shares: a counted creation asks the faults, then holds the device; any other
// call into the device only holds it. The caller disposes the hold once its forwarded call returns.
internal abstract class CreationDoorMember(Func<ReleaseGate.Hold> hold, GpuCreationFaults? faults) {
    protected ReleaseGate.Hold Enter(GpuCreationKind kind) {
        faults?.Enter(kind: kind);

        return hold();
    }
    protected ReleaseGate.Hold Hold() => hold();
}

file sealed class DoorAccelerationStructures(IGpuAccelerationStructures inner, Func<ReleaseGate.Hold> hold, GpuCreationFaults? faults) : CreationDoorMember(faults: faults, hold: hold), IGpuAccelerationStructures {
    public GpuAccelerationStructureSizes Size(in GpuAccelerationStructureInputs inputs) {
        using var held = Hold();

        return inner.Size(inputs: in inputs);
    }
    public IGpuAccelerationStructure Create(GpuAccelerationStructureLevel level, ulong sizeBytes, in GpuObjectName name) {
        using var held = Hold();

        return inner.Create(level: level, name: in name, sizeBytes: sizeBytes);
    }
    public void WriteDescriptor(nint descriptorSetHandle, uint binding, IGpuAccelerationStructure structure) {
        using var held = Hold();

        inner.WriteDescriptor(binding: binding, descriptorSetHandle: descriptorSetHandle, structure: structure);
    }
}
file sealed class DoorBindings(IGpuBindings inner, Func<ReleaseGate.Hold> hold, GpuCreationFaults? faults) : CreationDoorMember(faults: faults, hold: hold), IGpuBindings {
    public ulong MaxConstantBufferBytes => inner.MaxConstantBufferBytes;
    public ulong MaxStorageBufferBytes => inner.MaxStorageBufferBytes;
    public long HeapReleaseRevision => inner.HeapReleaseRevision;
    public Collections.ReferenceRevision CommandPublication(nint descriptorSetHandle) => inner.CommandPublication(descriptorSetHandle);

    public nint AllocateSet(nint poolHandle, nint descriptorSetLayoutHandle, in GpuObjectName name) {
        using var held = Hold();

        return inner.AllocateSet(descriptorSetLayoutHandle: descriptorSetLayoutHandle, name: name, poolHandle: poolHandle);
    }
    public bool CanAdmit(string owner, IReadOnlyList<GpuDescriptorPoolSizes> pools, out string refusal) =>
        inner.CanAdmit(owner: owner, pools: pools, refusal: out refusal);
    public nint CreatePool(in GpuDescriptorPoolSizes sizes, in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.BindingsPool);

        return inner.CreatePool(name: name, sizes: in sizes);
    }
    public nint CreateSampler(GpuSamplerFilter filter = GpuSamplerFilter.Linear) {
        using var held = Hold();

        return inner.CreateSampler(filter: filter);
    }
    public void DestroyPool(nint poolHandle) =>
        inner.DestroyPool(poolHandle: poolHandle);
    public void DestroySampler(nint samplerHandle) =>
        inner.DestroySampler(samplerHandle: samplerHandle);
    public void WriteBuffer(nint descriptorSetHandle, uint binding, nint bufferHandle, ulong bufferSize, GpuBindingKind kind, uint elementStride, uint arrayElement, ulong offsetBytes) {
        using var held = Hold();

        inner.WriteBuffer(arrayElement: arrayElement, binding: binding, bufferHandle: bufferHandle, bufferSize: bufferSize, descriptorSetHandle: descriptorSetHandle, elementStride: elementStride, kind: kind, offsetBytes: offsetBytes);
    }
    public void WriteConstantBuffer(nint descriptorSetHandle, uint binding, uint arrayElement, nint bufferHandle, ulong bufferSize) {
        using var held = Hold();

        inner.WriteConstantBuffer(arrayElement: arrayElement, binding: binding, bufferHandle: bufferHandle, bufferSize: bufferSize, descriptorSetHandle: descriptorSetHandle);
    }
    public void WriteSampledImage(nint descriptorSetHandle, uint binding, uint arrayElement, nint imageViewHandle) {
        using var held = Hold();

        inner.WriteSampledImage(arrayElement: arrayElement, binding: binding, descriptorSetHandle: descriptorSetHandle, imageViewHandle: imageViewHandle);
    }
    public void WriteSampler(nint descriptorSetHandle, uint binding, uint arrayElement, nint samplerHandle) {
        using var held = Hold();

        inner.WriteSampler(arrayElement: arrayElement, binding: binding, descriptorSetHandle: descriptorSetHandle, samplerHandle: samplerHandle);
    }
    public void WriteStorageImage(nint descriptorSetHandle, uint binding, uint arrayElement, nint imageViewHandle) {
        using var held = Hold();

        inner.WriteStorageImage(arrayElement: arrayElement, binding: binding, descriptorSetHandle: descriptorSetHandle, imageViewHandle: imageViewHandle);
    }
}
file sealed class DoorBufferFactory(IGpuBufferFactory inner, Func<ReleaseGate.Hold> hold, GpuCreationFaults? faults) : CreationDoorMember(faults: faults, hold: hold), IGpuBufferFactory {
    public ulong MappedChunkBytes => inner.MappedChunkBytes;

    public IGpuBuffer CreateDeviceLocal(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.Buffer);

        return inner.CreateDeviceLocal(name: name, sizeBytes: sizeBytes, usage: usage);
    }
    public IGpuMappedBuffer? TryCreateMapped(ulong reservedBytes, GpuBufferUsage usage, in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.Buffer);

        return inner.TryCreateMapped(name: name, reservedBytes: reservedBytes, usage: usage);
    }
    public IGpuStorageBuffer CreateHostVisible(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.Buffer);

        return inner.CreateHostVisible(name: name, sizeBytes: sizeBytes, usage: usage);
    }
    public IGpuStorageBuffer CreateHostVisibleDeviceLocal(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.Buffer);

        return inner.CreateHostVisibleDeviceLocal(name: name, sizeBytes: sizeBytes, usage: usage);
    }
    public IGpuStorageBuffer CreateHostVisible(ReadOnlySpan<byte> data, GpuBufferUsage usage, in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.Buffer);

        return inner.CreateHostVisible(data: data, name: name, usage: usage);
    }
    public IGpuReadbackBuffer CreateReadback(ulong sizeBytes, in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.Buffer);

        return inner.CreateReadback(name: name, sizeBytes: sizeBytes);
    }
}
file sealed class DoorCommandPoolFactory(IGpuCommandPoolFactory inner, Func<ReleaseGate.Hold> hold, GpuCreationFaults? faults) : CreationDoorMember(faults: faults, hold: hold), IGpuCommandPoolFactory {
    public IGpuCommandPool Create(in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.CommandPool);

        return inner.Create(name: name);
    }
}
file sealed class DoorImageFactory(IGpuImageFactory inner, Func<ReleaseGate.Hold> hold, GpuCreationFaults? faults) : CreationDoorMember(faults: faults, hold: hold), IGpuImageFactory {
    public IGpuImage Create(GpuPixelFormat format, uint width, uint height, GpuImageUsage usage, in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.Image);

        return inner.Create(format: format, height: height, name: name, usage: usage, width: width);
    }
    public IGpuImage CreateDepth(in GpuDepthAttachment attachment, uint width, uint height, bool sampled, in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.Image);

        return inner.CreateDepth(attachment: in attachment, height: height, name: name, sampled: sampled, width: width);
    }
}
file sealed class DoorPipelineFactory(IGpuPipelineFactory inner, Func<ReleaseGate.Hold> hold, GpuCreationFaults? faults) : CreationDoorMember(faults: faults, hold: hold), IGpuPipelineFactory {
    public IGpuComputePipeline Create(IGpuShaderModule computeShaderModule, GpuComputePipelineDescription description, in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.Pipeline);

        return inner.Create(computeShaderModule: computeShaderModule, description: description, name: name);
    }
    public IGpuPipeline Create(IGpuRenderPass renderPass, IGpuShaderModule vertexShaderModule, IGpuShaderModule? fragmentShaderModule, GpuGraphicsPipelineDescription description, in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.Pipeline);

        return inner.Create(description: description, fragmentShaderModule: fragmentShaderModule, name: name, renderPass: renderPass, vertexShaderModule: vertexShaderModule);
    }
}
file sealed class DoorRenderPassFactory(IGpuRenderPassFactory inner, Func<ReleaseGate.Hold> hold, GpuCreationFaults? faults) : CreationDoorMember(faults: faults, hold: hold), IGpuRenderPassFactory {
    public IGpuRenderPass Create(GpuRenderPassDescription description, in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.RenderPass);

        return inner.Create(description: description, name: name);
    }
    public IGpuFramebuffer CreateFramebuffer(IGpuRenderPass renderPass, IReadOnlyList<IGpuImage> colors, IGpuImage? depth, (uint Width, uint Height)? extent = null) {
        using var held = Enter(kind: GpuCreationKind.Framebuffer);

        return inner.CreateFramebuffer(colors: colors, depth: depth, extent: extent, renderPass: renderPass);
    }
}
file sealed class DoorShaderModuleFactory(IGpuShaderModuleFactory inner, Func<ReleaseGate.Hold> hold, GpuCreationFaults? faults) : CreationDoorMember(faults: faults, hold: hold), IGpuShaderModuleFactory {
    public IGpuShaderModule Create(GpuShaderStage stage, ReadOnlyMemory<byte> bytecode, string name = "") {
        using var held = Enter(kind: GpuCreationKind.ShaderModule);

        return inner.Create(bytecode: bytecode, name: name, stage: stage);
    }
}
file sealed class DoorTimestampFactory(IGpuTimestampFactory inner, Func<ReleaseGate.Hold> hold, GpuCreationFaults? faults) : CreationDoorMember(faults: faults, hold: hold), IGpuTimestampFactory {
    public IGpuTimestampPool? Create(uint count, in GpuObjectName name) {
        using var held = Enter(kind: GpuCreationKind.TimestampPool);

        return inner.Create(count: count, name: in name);
    }
}
file sealed class DoorSurfaceTransferFactory(IGpuSurfaceTransferFactory inner, Func<ReleaseGate.Hold> hold, GpuCreationFaults? faults) : CreationDoorMember(faults: faults, hold: hold), IGpuSurfaceTransferFactory {
    // The readback, upload and import objects create on the device only through the services (the door) or under a hold
    // of their own, so making one needs no hold.
    public IGpuSurfaceReadback CreateReadback() => inner.CreateReadback();
    public IGpuSurfaceUpload CreateUpload() => inner.CreateUpload();
    public IGpuSurfaceImport CreateImport() => inner.CreateImport();
    public bool TryImportFence(nint sharedHandle, [NotNullWhen(true)] out IGpuSharedFence? fence, out string refusal) {
        using var held = Hold();

        return inner.TryImportFence(fence: out fence, refusal: out refusal, sharedHandle: sharedHandle);
    }
    public bool TryImportWritable(nint sharedHandle, nint sharedFenceHandle, GpuPixelFormat format, uint width, uint height, GpuImageUsage usage, [NotNullWhen(true)] out IGpuExportableImage? image, out string refusal) {
        using var held = Hold();

        return inner.TryImportWritable(format: format, height: height, image: out image, refusal: out refusal, sharedFenceHandle: sharedFenceHandle, sharedHandle: sharedHandle, usage: usage, width: width);
    }
}
