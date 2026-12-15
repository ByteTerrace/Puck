using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.Abstractions.Gpu;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.World.Tests;

/// <summary>The shipped spatial resolve preserves the analytic step colors, and copies a grid of its output's own
/// extent exactly. These inputs isolate the resolver from the surface pass: every visibility record is a miss, and every binding the spatial path does not read holds a filler of its kind, while the
/// reduced-world canary exercises its ordinary package recorder. Every output transport element is poisoned before the
/// dispatch and read back afterwards: native copies carry the sample tag and zero distance, reconstructed misses carry
/// zero weights, and both formats overwrite the second packed word. An accepted finite history with a chroma
/// perturbation preserves its valid luminance while each component enters the current neighborhood's box.</summary>
[SupportedOSPlatform("windows10.0.15063")]
[Trait("Category", "Gpu")]
public sealed class SdfResolveDeviceLawTests {
    private const uint RenderWidth = 16;
    private const uint RenderHeight = 48;
    private const uint OutputWidth = 64;
    private const uint OutputHeight = 192;

    [Fact]
    public void VulkanResolvesTheAnalyticColors() {
        using var device = HeadlessVulkanDevice.Create(applicationName: nameof(SdfResolveDeviceLawTests));

        Verify(services: device.Services, extension: ".spv");
    }
    [Fact]
    public void DirectXResolvesTheAnalyticColors() {
        using var device = DirectXTestDevices.Hardware();

        Verify(services: device.Services, extension: ".dxil");
    }
    [Fact]
    public void VulkanClipsNarrowChromaWithoutChangingValidLuminance() {
        using var device = HeadlessVulkanDevice.Create(applicationName: nameof(SdfResolveDeviceLawTests));

        _ = Run(services: device.Services, extension: ".spv", sharpness: 1f,
            width: RenderWidth, height: RenderHeight, narrowChromaHistory: true);
    }
    [Fact]
    public void DirectXClipsNarrowChromaWithoutChangingValidLuminance() {
        using var device = DirectXTestDevices.Hardware();

        _ = Run(services: device.Services, extension: ".dxil", sharpness: 1f,
            width: RenderWidth, height: RenderHeight, narrowChromaHistory: true);
    }

    private static void Verify(GpuDeviceServices services, string extension) {
        foreach (var sharpness in new[] { 0f, 1f }) {
            var color = Run(extension: extension, height: OutputHeight, services: services,
                sharpness: sharpness, width: OutputWidth);
            // Hand-derived values at fractions 1/8 and 7/8; the source stores its middle band as codes 64 and 191.
            Check(color: color, value: ((sharpness == 0f) ? 0.125f : 0.083984375f), width: OutputWidth, x: 30, y: 20);
            Check(color: color, value: ((sharpness == 0f) ? 0.875f : 0.916015625f), width: OutputWidth, x: 33, y: 20);
            Check(color: color, value: ((sharpness == 0f) ? 0.3132353f : 0.2928079f), width: OutputWidth, x: 30, y: 90);
            Check(color: color, value: (64f / 255f), width: OutputWidth, x: 29, y: 90);
            Check(color: color, value: ((sharpness == 0f) ? 0.3132353f : 0.2928079f), width: OutputWidth, x: 2, y: 150);
        }
        var native = Run(extension: extension, height: RenderHeight, services: services,
            sharpness: 1f, width: RenderWidth);

        Check(color: native, value: 0f, width: RenderWidth, x: 7, y: 8);
        Check(color: native, value: 1f, width: RenderWidth, x: 8, y: 8);

        // Eight equally weighted grays 0/7 .. 7/7 have mean 1/2. At phase zero the current neighborhood is black;
        // at phase seven it is white. Neither phase may clamp the other seven out of a stationary window. Under a
        // displaced camera the window's receiver is a surface these taps miss, so the pixel shows this phase alone.
        foreach (var phase in new[] { 0u, 7u }) {
            var stationary = Run(extension: extension, height: RenderHeight, services: services,
                sharpness: 1f, width: RenderWidth, stationaryPhase: phase);

            Check(color: stationary, value: 0.5f, width: RenderWidth, x: ((phase == 0u) ? 2u : 13u), y: 8);
            var disoccluded = Run(extension: extension, height: RenderHeight, services: services,
                sharpness: 1f, width: RenderWidth, stationaryPhase: phase, displacedCamera: true);

            Check(color: disoccluded, value: (phase / 7f), width: RenderWidth, x: ((phase == 0u) ? 2u : 13u), y: 8);
        }

        // A history that gathered no weight shows this frame's samples, so a poisoned one shows what a finite one does.
        var unweighted = Run(extension: extension, height: RenderHeight, services: services,
            sharpness: 1f, width: RenderWidth, poisonedHistory: ((Half)0.5f));

        foreach (var poison in new[] { Half.NaN, Half.PositiveInfinity, Half.NegativeInfinity }) {
            var recovered = Run(extension: extension, height: RenderHeight, services: services,
                sharpness: 1f, width: RenderWidth, poisonedHistory: poison);

            Assert.Equal(actual: recovered, expected: unweighted);
        }
        var history = Run(extension: extension, height: RenderHeight, services: services,
            sharpness: 1f, width: RenderWidth, poisonCurrent: true);

        Assert.All(collection: history, action: value => Assert.True(condition: Half.IsFinite(value: value)));
        for (var pixel = 0; (pixel < (history.Length / 4)); pixel++) {
            Assert.Equal(expected: ((Half)0f), actual: history[((pixel * 4) + 3)]);
        }
    }
    // A gray in [0, 1] as the kernels pack a color in one word (Shared/shared-exponent.hlsli): three nine-bit mantissas
    // under a five-bit exponent biased by fifteen.
    private static uint SharedExponentGray(float gray) {
        if (gray <= 0f) {
            return 0u;
        }

        var exponent = (Math.Max(val1: -16, val2: ((int)MathF.Floor(x: MathF.Log2(x: gray)))) + 16);
        var mantissa = ((uint)MathF.Floor(x: ((gray * MathF.Pow(x: 2f, y: (24 - exponent))) + 0.5f)));

        if (mantissa == 512u) {
            exponent++;
            mantissa = 256u;
        }

        return (mantissa | (mantissa << 9) | (mantissa << 18) | (((uint)exponent) << 27));
    }
    private static void Check(Half[] color, uint width, uint x, uint y, float value) {
        var offset = ((int)(((y * width) + x) * 4));

        for (var channel = 0; (channel < 3); channel++) {
            Assert.InRange(actual: MathF.Abs(x: (((float)color[(offset + channel)]) - value)), low: 0f, high: 0.0005f);
        }
        Assert.Equal(expected: ((Half)1f), actual: color[(offset + 3)]);
    }
    private static Half[] Run(GpuDeviceServices services, string extension, float sharpness, uint width, uint height, Half? poisonedHistory = null, bool poisonCurrent = false, bool narrowChromaHistory = false, uint? stationaryPhase = null, bool displacedCamera = false) {
        var seededHistory = (narrowChromaHistory || stationaryPhase.HasValue);
        var temporal = (poisonedHistory.HasValue || poisonCurrent || seededHistory);
        var parameters = SdfWorldInterfaces.ResolveParameters;
        var block = new byte[parameters.SizeBytes];

        parameters.WriteExtent(block: block, height: height, width: width);
        void Word(string member, uint value, int lane = 0) => BinaryPrimitives.WriteUInt32LittleEndian(
            destination: block.AsSpan(start: (((int)parameters.BlockOffsetOf(member: member)) + (lane * 4))), value: value);
        Word(member: SdfWorldPackage.ImageExtent, value: RenderWidth);
        Word(lane: 1, member: SdfWorldPackage.ImageExtent, value: RenderHeight);
        Word(member: SdfWorldPackage.UpscaleSharpness, value: BitConverter.SingleToUInt32Bits(value: sharpness));
        if (temporal) {
            void Float(string member, float value, int lane = 0) => Word(member: member, value: BitConverter.SingleToUInt32Bits(value: value), lane: lane);

            Word(member: SdfWorldPackage.Temporal, value: 1u);
            Word(member: SdfWorldPackage.HistoryFrames, value: (stationaryPhase is { } phase ? (SdfWorldPackage.NativeTemporalPeriod + phase) : 1u));
            Float(member: SdfWorldPackage.ViewRight, value: 1f);
            Float(lane: 1, member: SdfWorldPackage.ViewUp, value: 1f);
            Float(lane: 2, member: SdfWorldPackage.ViewForward, value: 1f);
            Float(member: SdfWorldPackage.TanHalfFieldOfView, value: 0.5f);
            Float(member: SdfWorldPackage.AspectRatio, value: 1f);
            Float(member: SdfWorldPackage.FarDistance, value: 40f);
            Float(lane: 3, member: SdfWorldPackage.PreviousView, value: 1f);
            Float(member: SdfWorldPackage.PreviousView, value: (displacedCamera ? 0.1f : 0f));
            Float(lane: 4, member: SdfWorldPackage.PreviousView, value: 1f);
            Float(lane: 7, member: SdfWorldPackage.PreviousView, value: 0.5f);
            Float(lane: 9, member: SdfWorldPackage.PreviousView, value: 1f);
            Float(lane: 11, member: SdfWorldPackage.PreviousView, value: 1f);
            Float(lane: 14, member: SdfWorldPackage.PreviousView, value: 1f);
            Float(lane: 16, member: SdfWorldPackage.PreviousView, value: RenderWidth);
            Float(lane: 17, member: SdfWorldPackage.PreviousView, value: RenderHeight);
        }
        var source = new byte[((RenderWidth * RenderHeight) * 4)];

        for (var y = 0u; (y < RenderHeight); y++) {
            for (var x = 0u; (x < RenderWidth); x++) {
                var value = ((byte)((y < 16) ? ((x < 8) ? 0 : 255) : ((x < ((y < 32) ? 8 : 1)) ? 64 : 191)));
                var offset = (((y * RenderWidth) + x) * 4);

                source[offset] = value; source[(offset + 1)] = value; source[(offset + 2)] = value; source[(offset + 3)] = 255;
            }
        }
        var layout = parameters.Layout.PipelineLayout(stages: GpuShaderStage.Compute);
        var description = new GpuComputePipelineDescription(Bindings: [], Layout: layout, Name: "sdf-resolve-proof", PushConstantBinding: null);
        using var module = services.ShaderModuleFactory.Create(stage: GpuShaderStage.Compute,
            bytecode: File.ReadAllBytes(path: Path.Combine(path1: SdfKernelSet.DefaultDirectory, path2: ("sdf-resolve.comp" + extension))));
        using var pipeline = services.PipelineFactory.Create(computeShaderModule: module, description: description, name: default);
        var padded = new byte[((((((ulong)block.Length) + IGpuBindings.ConstantBufferAlignment) - 1UL) / IGpuBindings.ConstantBufferAlignment) * IGpuBindings.ConstantBufferAlignment)];

        block.CopyTo(array: padded, index: 0);
        using var constants = services.BufferFactory.CreateHostVisible(data: padded, name: default, usage: GpuBufferUsage.Uniform);
        using var fillerBlock = services.BufferFactory.CreateHostVisible(data: new byte[padded.Length], name: default, usage: GpuBufferUsage.Uniform);
        using var fillerBuffer = services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: Math.Max(val1: 4096UL, val2: ((((ulong)(SdfWorldPackage.HistorySurfaceWords * sizeof(uint))) * width) * height)), usage: GpuBufferUsage.Storage);
        using var fillerStorage = services.ImageFactory.Create(format: GpuPixelFormat.R16G16B16A16Float, height: 1, name: default, usage: GpuImageUsage.Storage, width: 1);
        using var historyOutput = (temporal ? services.ImageFactory.Create(format: GpuPixelFormat.R16G16B16A16Float, height: height, name: default, usage: GpuImageUsage.Storage, width: width) : null);
        using var historySurface = (temporal ? services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: ((((ulong)(SdfWorldPackage.HistorySurfaceWords * sizeof(uint))) * width) * height), usage: GpuBufferUsage.Storage) : null);
        var historyInputBytes = new byte[checked((int)(((SdfWorldPackage.HistorySurfaceWords * sizeof(uint)) * width) * height))];
        // The stationary window the resolve updates in place: zero (no phase) unless a stationary window is seeded.
        var windowBytes = new byte[checked((int)(((SdfWorldPackage.HistoryWindowWords * sizeof(uint)) * width) * height))];

        if (seededHistory) {
            for (var pixel = 0; (pixel < (width * height)); pixel++) {
                // The surface is planar (frame/sdf-history-surface.hlsli): word w of every pixel lies in plane w.
                int Address(uint word) => checked((int)((((word * width) * height) + pixel) * sizeof(uint)));
                // A miss's identity and ray distance are zero; its receiver word holds a full period's weight, the
                // weight field's largest step.
                BinaryPrimitives.WriteUInt32LittleEndian(destination: historyInputBytes.AsSpan(start: Address(word: 1u)), value: (0x3Fu << 14));
                if (stationaryPhase.HasValue) {
                    // The window shares the surface's planar layout in its own buffer: a phase's color over its coverage
                    // as a shared-exponent word, and the phases word every phase present at full coverage.
                    void Write(uint word, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(
                        destination: windowBytes.AsSpan(start: Address(word: word)), value: value);

                    BinaryPrimitives.WriteUInt32LittleEndian(destination: historyInputBytes.AsSpan(start: Address(word: 0u)), value: (displacedCamera ? 1u : 0u));
                    BinaryPrimitives.WriteUInt32LittleEndian(destination: historyInputBytes.AsSpan(start: Address(word: 2u)), value: uint.MaxValue);
                    for (var phase = 0u; phase < SdfWorldPackage.NativeTemporalPeriod; phase++) {
                        Write(word: phase, value: SharedExponentGray(gray: (phase / 7f)));
                    }
                }
            }
        }
        using var historyInput = (seededHistory ? services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: ((ulong)historyInputBytes.Length), usage: GpuBufferUsage.Storage) : null);
        using var historySeed = (seededHistory ? services.BufferFactory.CreateHostVisible(data: historyInputBytes, name: default, usage: GpuBufferUsage.Storage) : null);
        using var historyWindow = (temporal ? services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: ((ulong)windowBytes.Length), usage: GpuBufferUsage.Storage) : null);
        using var windowSeed = (temporal ? services.BufferFactory.CreateHostVisible(data: windowBytes, name: default, usage: GpuBufferUsage.Storage) : null);
        using var counters = services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: ((ulong)GpuKernelCounters.RowBytes), usage: GpuBufferUsage.Storage);
        // Every record a miss. Each output pixel's transport occupies the structured element declared by the resolve
        // interface, including both packed words.
        using var visibility = services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: ((((ulong)RenderWidth) * RenderHeight) * SdfWorldPackage.VisibilityRecordByteLength), usage: GpuBufferUsage.Storage);
        var transportStride = parameters.Layout.Bindings.Single(predicate: binding => (binding.Name == SdfWorldPackage.TransportWritten)).ElementStride;

        Assert.Equal(actual: transportStride, expected: (2u * sizeof(uint)));
        using var transport = services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: ((((ulong)width) * height) * transportStride), usage: GpuBufferUsage.Storage);
        var tiles = ShaderPipelineStorageCounts.Tiles(width: width, height: height);
        using var resolvedTiles = services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: (tiles * sizeof(uint)), usage: GpuBufferUsage.Storage);
        var poisonedTransport = new byte[checked((int)transport.SizeBytes)];

        Array.Fill(array: poisonedTransport, value: ((byte)0xa5));
        using var transportSeed = services.BufferFactory.CreateHostVisible(data: poisonedTransport, name: default, usage: GpuBufferUsage.Storage);
        using var transportReadback = services.BufferFactory.CreateReadback(name: default, sizeBytes: transport.SizeBytes);
        using var output = services.ImageFactory.Create(format: GpuPixelFormat.R16G16B16A16Float, height: height, name: default, usage: GpuImageUsage.Storage, width: width);
        using var upload = services.SurfaceTransferFactory.CreateUpload();
        var sourceFormat = GpuPixelFormat.R8G8B8A8Unorm;

        if (poisonCurrent) {
            source = MemoryMarshal.AsBytes(span: Enumerable.Repeat(element: Half.PositiveInfinity, count: source.Length).ToArray().AsSpan()).ToArray();
            sourceFormat = GpuPixelFormat.R16G16B16A16Float;
        }
        if (narrowChromaHistory) {
            var grays = new Half[((RenderWidth * RenderHeight) * 4)];

            for (var y = 0u; (y < RenderHeight); y++) {
                for (var x = 0u; (x < RenderWidth); x++) {
                    var offset = (((y * RenderWidth) + x) * 4);
                    var gray = ((Half)((x < 8) ? 0.25f : 0.75f));

                    grays[offset] = gray; grays[(offset + 1)] = gray; grays[(offset + 2)] = gray; grays[(offset + 3)] = ((Half)1f);
                }
            }
            source = MemoryMarshal.AsBytes(span: grays.AsSpan()).ToArray();
            sourceFormat = GpuPixelFormat.R16G16B16A16Float;
        }
        var sourceView = upload.Upload(pixels: source, format: sourceFormat, width: RenderWidth, height: RenderHeight);
        using var fillerUpload = services.SurfaceTransferFactory.CreateUpload();
        var fillerSampled = fillerUpload.Upload(pixels: new byte[4], format: GpuPixelFormat.R8G8B8A8Unorm, width: 1, height: 1);
        using var historyUpload = services.SurfaceTransferFactory.CreateUpload();
        var historyView = fillerSampled;

        if (temporal) {
            var previous = new Half[((width * height) * 4)];

            for (var pixel = 0; (pixel < (previous.Length / 4)); pixel++) {
                for (var channel = 0; (channel < 3); channel++) { previous[((pixel * 4) + channel)] = (poisonedHistory ?? ((Half)(narrowChromaHistory ? ((channel == 1) ? 0.74951171875f : 0.75f) : 0.5f))); }
                previous[((pixel * 4) + 3)] = ((Half)8f);
            }
            historyView = historyUpload.Upload(pixels: MemoryMarshal.AsBytes(span: previous.AsSpan()).ToArray(), format: GpuPixelFormat.R16G16B16A16Float, width: width, height: height);
        }
        var sampler = services.Bindings.CreateSampler();
        using var readback = services.SurfaceTransferFactory.CreateReadback();
        using var commands = services.CommandPoolFactory.Create(name: default);
        var pool = services.Bindings.CreatePool(name: default, sizes: GpuDescriptorPoolSizes.ForGroups(groups: layout.Groups));

        try {
            uint Binding(string member) => SdfKernelInterfaces.BindingOf(layout: parameters.Layout, member: member);
            var named = new Dictionary<uint, nint> {
                [Binding(member: SdfWorldPackage.CurrentColor)] = sourceView,
                [Binding(member: SdfWorldPackage.Output)] = output.ImageViewHandle,
                [Binding(member: SdfWorldPackage.HistoryColor)] = historyView,
                [Binding(member: SdfWorldPackage.HistoryColorWritten)] = (historyOutput?.ImageViewHandle ?? fillerStorage.ImageViewHandle),
            };
            var buffers = new Dictionary<uint, IGpuBuffer> {
                [Binding(member: ShaderWorkCounters.Buffer)] = counters,
                [Binding(member: SdfWorldPackage.VisibilityRecords)] = visibility,
                [Binding(member: SdfWorldPackage.TransportWritten)] = transport,
                [Binding(member: SdfWorldPackage.ResolvedTilesWritten)] = resolvedTiles,
            };

            if (historyInput is not null) {
                buffers[Binding(member: SdfWorldPackage.HistorySurface)] = historyInput;
            }
            var sets = new List<(uint Group, nint Set)>();

            foreach (var group in parameters.Layout.Groups) {
                var set = services.Bindings.AllocateSet(descriptorSetLayoutHandle: pipeline.GroupLayoutHandles[((int)group.Set)], name: default, poolHandle: pool);
                var resolves = (group.Group == ShaderInterfaceGroup.Pass);

                sets.Add(item: (group.Set, set));
                foreach (var binding in group.Bindings.Where(predicate: static binding => !binding.Pushed)) {
                    for (var element = 0u; (element < binding.Count); element++) {
                        switch (binding.Kind) {
                            case GpuBindingKind.ConstantBuffer:
                                var buffer = (resolves ? constants : fillerBlock);

                                services.Bindings.WriteConstantBuffer(descriptorSetHandle: set, binding: binding.Binding, arrayElement: element, bufferHandle: buffer.BufferHandle, bufferSize: buffer.SizeBytes);
                                break;
                            case GpuBindingKind.SampledImage:
                                services.Bindings.WriteSampledImage(descriptorSetHandle: set, binding: binding.Binding, arrayElement: element,
                                    imageViewHandle: ((resolves && named.TryGetValue(key: binding.Binding, value: out var view)) ? view : fillerSampled));
                                break;
                            case GpuBindingKind.StorageImage:
                                services.Bindings.WriteStorageImage(descriptorSetHandle: set, binding: binding.Binding, arrayElement: element,
                                    imageViewHandle: ((resolves && named.TryGetValue(key: binding.Binding, value: out var image)) ? image : fillerStorage.ImageViewHandle));
                                break;
                            case GpuBindingKind.Sampler:
                                services.Bindings.WriteSampler(descriptorSetHandle: set, binding: binding.Binding, arrayElement: element, samplerHandle: sampler);
                                break;
                            default:
                                var storage = ((resolves && buffers.TryGetValue(key: binding.Binding, value: out var bound)) ? bound : fillerBuffer);

                                if (resolves && (binding.Binding == Binding(member: SdfWorldPackage.HistorySurfaceWritten)) && (historySurface is not null)) {
                                    storage = historySurface;
                                }
                                if (resolves && (binding.Binding == Binding(member: SdfWorldPackage.HistoryWindowWritten)) && (historyWindow is not null)) {
                                    storage = historyWindow;
                                }

                                services.Bindings.WriteBuffer(descriptorSetHandle: set, binding: binding.Binding, bufferHandle: storage.BufferHandle,
                                    bufferSize: storage.SizeBytes, kind: binding.Kind, elementStride: binding.ElementStride);
                                break;
                        }
                    }
                }
            }
            var recorder = services.Recorder;
            var command = commands.CommandBufferHandle;

            recorder.BeginCommandBuffer(commandBufferHandle: command);
            if (historyInput is not null) {
                recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: historyInput.BufferHandle,
                    sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe, destinationAccessMask: GpuAccess.TransferWrite, destinationStageMask: GpuStage.Transfer);
                recorder.CopyBuffer(commandBufferHandle: command, destinationBufferHandle: historyInput.BufferHandle,
                    sizeBytes: historyInput.SizeBytes, sourceBufferHandle: historySeed!.BufferHandle);
                recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: historyInput.BufferHandle,
                    sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer, destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
            }
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: transport.BufferHandle,
                sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe, destinationAccessMask: GpuAccess.TransferWrite, destinationStageMask: GpuStage.Transfer);
            recorder.CopyBuffer(commandBufferHandle: command, destinationBufferHandle: transport.BufferHandle,
                sizeBytes: transport.SizeBytes, sourceBufferHandle: transportSeed.BufferHandle);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: transport.BufferHandle,
                sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer, destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: resolvedTiles.BufferHandle,
                sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe, destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            if (temporal) {
                recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: historyOutput!.ImageHandle,
                    sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe, oldLayout: GpuImageLayout.Undefined,
                    destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader, newLayout: GpuImageLayout.General);
                recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: historySurface!.BufferHandle,
                    sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe,
                    destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
                recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: historyWindow!.BufferHandle,
                    sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe, destinationAccessMask: GpuAccess.TransferWrite, destinationStageMask: GpuStage.Transfer);
                recorder.CopyBuffer(commandBufferHandle: command, destinationBufferHandle: historyWindow.BufferHandle,
                    sizeBytes: historyWindow.SizeBytes, sourceBufferHandle: windowSeed!.BufferHandle);
                recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: historyWindow.BufferHandle,
                    sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer,
                    destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), destinationStageMask: GpuStage.ComputeShader);
                recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: fillerBuffer.BufferHandle,
                    sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe,
                    destinationAccessMask: GpuAccess.TransferWrite, destinationStageMask: GpuStage.Transfer);
                recorder.ClearStorageBuffer(commandBufferHandle: command, bufferHandle: fillerBuffer.BufferHandle, sizeBytes: fillerBuffer.SizeBytes);
                recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: fillerBuffer.BufferHandle,
                    sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer,
                    destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
            }
            recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: output.ImageHandle,
                sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe, oldLayout: GpuImageLayout.Undefined,
                destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader, newLayout: GpuImageLayout.General);
            recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: fillerStorage.ImageHandle,
                sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe, oldLayout: GpuImageLayout.Undefined,
                destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader, newLayout: GpuImageLayout.General);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: counters.BufferHandle,
                sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe, destinationAccessMask: GpuAccess.TransferWrite, destinationStageMask: GpuStage.Transfer);
            recorder.ClearStorageBuffer(commandBufferHandle: command, bufferHandle: counters.BufferHandle, sizeBytes: counters.SizeBytes);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: counters.BufferHandle,
                sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer, destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: visibility.BufferHandle,
                sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe, destinationAccessMask: GpuAccess.TransferWrite, destinationStageMask: GpuStage.Transfer);
            recorder.ClearStorageBuffer(commandBufferHandle: command, bufferHandle: visibility.BufferHandle, sizeBytes: visibility.SizeBytes);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: visibility.BufferHandle,
                sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer, destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
            recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, pipelineHandle: pipeline.Handle);
            foreach (var (group, set) in sets) {
                recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, descriptorSetHandle: set, group: group, pipelineLayoutHandle: pipeline.LayoutHandle);
            }
            recorder.Dispatch(commandBufferHandle: command, groupCountX: ((width + 7) / 8), groupCountY: ((height + 7) / 8), groupCountZ: 1);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: transport.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader, destinationAccessMask: GpuAccess.TransferRead, destinationStageMask: GpuStage.Transfer);
            recorder.CopyBuffer(commandBufferHandle: command, destinationBufferHandle: transportReadback.BufferHandle,
                sizeBytes: transport.SizeBytes, sourceBufferHandle: transport.BufferHandle);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: transportReadback.BufferHandle,
                sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer, destinationAccessMask: GpuAccess.HostRead, destinationStageMask: GpuStage.Host);
            recorder.EndCommandBuffer(commandBufferHandle: command);
            services.QueueSubmitter.SubmitAndWait(commandBufferHandles: [command]);
            var colors = readback.Read(format: GpuPixelFormat.R16G16B16A16Float, height: height, width: width,
                sourceImageHandle: (temporal ? historyOutput!.ImageHandle : output.ImageHandle), sourceLayout: GpuImageLayout.General);
            var result = MemoryMarshal.Cast<byte, Half>(span: colors.Span).ToArray();

            if (narrowChromaHistory) {
                // At (8,8), the 3x3 holds gray .25 in the left column and .75 elsewhere: Co=Cg=0 while
                // Y spans [.25,.75]. History's one-half-step green perturbation gives valid Y=.749755859375.
                // Clipping its chroma leaves that Y alone. With k=exp(-4.08), the 3x3 weight is (1+2k)^2
                // and its weighted gray sum is (.75*(1+k)+.25*k)*(1+2k), joined with history weight eight.
                var k = Math.Exp(d: -4.08);
                var rowWeight = (1d + (2d * k));
                var expected = (((8d * 0.749755859375d) + (((0.75d * (1d + k)) + (0.25d * k)) * rowWeight)) / (8d + (rowWeight * rowWeight)));

                Check(color: result, value: ((float)expected), width: width, x: 8, y: 8);
                var offset = checked((int)(((8 * width) + 8) * 4));

                Assert.Equal(expected: result[offset], actual: result[(offset + 1)]);
                Assert.Equal(expected: result[offset], actual: result[(offset + 2)]);
            }

            var transportBytes = new byte[checked((int)transport.SizeBytes)];

            transportReadback.Read(destination: transportBytes);
            // A spatial copy of the grid's own extent carries its sample's word; a temporal pixel the coverage of its
            // misses, which no air composites with.
            var expectedLow = (((width == RenderWidth) && (height == RenderHeight) && !temporal)
                ? SdfSurfaceTransport.SampleWord(distance: 0f).Low : 0u);

            for (var pixel = 0; (pixel < (width * height)); pixel++) {
                var offset = checked((int)(pixel * transportStride));

                Assert.Equal(expected: expectedLow, actual: BinaryPrimitives.ReadUInt32LittleEndian(source: transportBytes.AsSpan(start: offset)));
                Assert.Equal(expected: 0u, actual: BinaryPrimitives.ReadUInt32LittleEndian(source: transportBytes.AsSpan(start: (offset + sizeof(uint)))));
            }
            return result;
        } finally {
            services.Bindings.DestroyPool(poolHandle: pool);
            services.Bindings.DestroySampler(samplerHandle: sampler);
        }
    }
}
