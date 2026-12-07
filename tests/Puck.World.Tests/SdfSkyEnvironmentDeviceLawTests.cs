using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.Abstractions.Gpu;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.World.Tests;

/// <summary>
/// CONTRACT UNDER TEST: the shipped environment kernels (<c>sdf-sky-environment.comp</c> and
/// <c>sdf-sky-environment-reduce.comp</c>) render the CPU reference's map (<see cref="SdfSkyEnvironment.Render"/>), every
/// texel's channel within one half-float step of it, and reduce it to the reference's projection of the map they wrote
/// (<see cref="SdfSkyEnvironment.Project"/>) within 1e-4 of the first coefficient's largest channel, for the default look's
/// gradient, a four-stop sky with a bright disc and a covering cloud layer, neither of which the map holds, and a tilted
/// sky frame under a second, turned gradient the lighting alone sees, masked to a cone and multiplied over the first,
/// two analytic panels, and every lighting-capable procedural kind. The noise and the clouds keep partial coverage over a
/// constant midrange backdrop, and the pattern uses a midrange palette: their
/// threshold and angular edges amplify input rounding, so one output half step is not a bound on arbitrary near-zero
/// procedural radiance. The half-step comparison holds these authored fixtures' reference agreement.
/// The map counts one sky evaluation per lit layer inside its mask and the kind's directional domain, plus two plane texels
/// written per direction, and the reduction nine texels and no evaluation; two runs on one device write the same bytes.
/// Every binding the kernels do not read holds a filler of its kind.
/// The live graph cases also hold actual copied pixels and their publication/taint across conversion-ring reuse,
/// and require a lighting Panorama to refresh its map and coefficients only when its acquired source changes.
/// </summary>
[SupportedOSPlatform("windows10.0.15063")]
[Trait("Category", "Gpu")]
public sealed partial class SdfSkyEnvironmentDeviceLawTests {
    private const int Coefficients = SdfSkyEnvironment.CoefficientCount;
    // The first detail row: past the map's and the reduction's pass rows and an unused plain row.
    private const int DetailRow = 3;

    [Fact]
    public void VulkanRendersTheReferencesMapAndCoefficients() {
        using var device = HeadlessVulkanDevice.Create(applicationName: nameof(SdfSkyEnvironmentDeviceLawTests));

        Verify(extension: ".spv", services: device.Services);
    }
    [Fact]
    public void DirectXRendersTheReferencesMapAndCoefficients() {
        using var device = DirectXTestDevices.Hardware();

        Verify(extension: ".dxil", services: device.Services);
    }

    private static void Verify(GpuDeviceServices services, string extension) {
        var tilted = Tilted();
        var tint = tilted.LayerAt(index: 1);
        var tiltedUp = SdfSky.FrameOf(up: tilted.FrameUp).Up;
        var aurora = new SdfSkyAurora { Intensity = 1f };
        // The octahedron's inner diamond is strictly above the horizon; texel centres on its edge evaluate no stars or
        // clouds. The aurora's lowest possible curtain and the tint's soft cone similarly bound their evaluations.
        var upperHemisphere = CountDirections(included: direction => (direction.Y > 0f));
        var tintDirections = CountDirections(included: direction => (Vector3.Dot(vector1: direction, vector2: tiltedUp) > (tint.MaskBand.W - tint.MaskSoftness)));
        var auroraDirections = CountDirections(included: direction => (direction.Y > ((aurora.Base - aurora.Fold) - .05f)));

        foreach (var (name, sky, evaluations) in new (string Name, SdfSky Sky, long Evaluations)[] {
            ("gradient", Backdrop(), SdfSkyEnvironment.Texels),
            ("four stops", FourStops(), SdfSkyEnvironment.Texels),
            ("tilted cone", tilted, (SdfSkyEnvironment.Texels + tintDirections)),
            ("panels", Panels(), (3L * SdfSkyEnvironment.Texels)),
            ("stars", Lit(parameters: new SdfSkyStars { Brightness = 2f, Density = 16f }), upperHemisphere),
            ("clouds", Lit(parameters: new SdfSkyClouds { Coverage = .6f }, withBackdrop: true), (upperHemisphere + SdfSkyEnvironment.Texels)),
            ("aurora", Lit(parameters: aurora), auroraDirections),
            ("noise", Lit(parameters: new SdfSkyNoise { Coverage = .5f }, withBackdrop: true), (2L * SdfSkyEnvironment.Texels)),
            ("pattern", Lit(parameters: new SdfSkyPattern { ColorA = new Vector3(value: .25f), ColorB = new Vector3(value: .75f) }), SdfSkyEnvironment.Texels),
        }) {
            var layers = new SdfSkyLayer[SdfSky.MaxLayers];

            sky.Pack(block: out var block, details: new SdfSkyDetails(), farDistance: 40f, layers: layers, lights: new SdfLights());

            var expected = new Vector3[SdfSkyEnvironment.Texels];

            SdfSkyEnvironment.Render(block: in block, layers: layers, map: expected);
            var reflectionLayers = layers.ToArray();

            for (var index = 0; (index < reflectionLayers.Length); index++) {
                if (reflectionLayers[index].Kind == SdfSkyLayerKind.Panel) {
                    reflectionLayers[index].Visibility = SdfSkyVisibility.Camera;
                }
            }
            var expectedReflection = new Vector3[SdfSkyEnvironment.Texels];

            SdfSkyEnvironment.Render(block: in block, layers: reflectionLayers, map: expectedReflection);

            var first = Run(block: block, extension: extension, layers: layers, services: services);
            var second = Run(block: block, extension: extension, layers: layers, services: services);

            Assert.Equal(actual: second.Map, expected: first.Map);
            Assert.Equal(actual: second.Coefficients, expected: first.Coefficients);
            Assert.Equal(actual: (first.MapTexels, first.ReduceTexels), expected: (8192L, 9L));
            Assert.True(condition: (first.Evaluations == evaluations), userMessage: $"The {name} map evaluated {first.Evaluations} layers; its directional domains require {evaluations}.");

            var map = new Vector3[SdfSkyEnvironment.Texels];

            for (var texel = 0; (texel < map.Length); texel++) {
                var low = BinaryPrimitives.ReadUInt32LittleEndian(source: first.Map.AsSpan(start: (texel * SdfSkyEnvironment.TexelBytes)));
                var high = BinaryPrimitives.ReadUInt32LittleEndian(source: first.Map.AsSpan(start: ((texel * SdfSkyEnvironment.TexelBytes) + 4)));

                map[texel] = new Vector3(
                    x: ((float)BitConverter.UInt16BitsToHalf(value: ((ushort)(low & 0xFFFFu)))),
                    y: ((float)BitConverter.UInt16BitsToHalf(value: ((ushort)(low >> 16)))),
                    z: ((float)BitConverter.UInt16BitsToHalf(value: ((ushort)(high & 0xFFFFu))))
                );
                foreach (var (actual, reference) in new[] { (map[texel].X, expected[texel].X), (map[texel].Y, expected[texel].Y), (map[texel].Z, expected[texel].Z) }) {
                    Assert.True(condition: (MathF.Abs(x: (actual - reference)) <= HalfStep(value: reference)), userMessage: $"The {name} map texel {texel} holds {map[texel]}; the reference holds {expected[texel]}.");
                }
                var reflectionOffset = ((SdfSkyEnvironment.Texels + texel) * SdfSkyEnvironment.TexelBytes);

                for (var channel = 0; (channel < 3); channel++) {
                    var actual = ((float)BitConverter.UInt16BitsToHalf(value: BinaryPrimitives.ReadUInt16LittleEndian(source: first.Map.AsSpan(start: (reflectionOffset + (channel * 2))))));
                    var reference = expectedReflection[texel][channel];

                    Assert.True(condition: (MathF.Abs(x: (actual - reference)) <= HalfStep(value: reference)), userMessage: $"The {name} reflection texel {texel}, channel {channel}: {actual}, reference {reference}.");
                }
            }

            var projected = new Vector3[Coefficients];

            SdfSkyEnvironment.Project(coefficients: projected, map: map);

            var bound = (1e-4f * MathF.Max(x: projected[0].X, y: MathF.Max(x: projected[0].Y, y: projected[0].Z)));

            for (var index = 0; (index < Coefficients); index++) {
                var offset = (index * 16);
                var actual = new Vector3(
                    x: BinaryPrimitives.ReadSingleLittleEndian(source: first.Coefficients.AsSpan(start: offset)),
                    y: BinaryPrimitives.ReadSingleLittleEndian(source: first.Coefficients.AsSpan(start: (offset + 4))),
                    z: BinaryPrimitives.ReadSingleLittleEndian(source: first.Coefficients.AsSpan(start: (offset + 8)))
                );
                var difference = Vector3.Abs(value: (actual - projected[index]));

                Assert.True(condition: (MathF.Max(x: difference.X, y: MathF.Max(x: difference.Y, y: difference.Z)) <= bound), userMessage: $"The {name} coefficient {index} is {actual}; the reference projects {projected[index]}.");
            }
        }
    }
    private static long CountDirections(Func<Vector3, bool> included) {
        var count = 0L;

        for (var y = 0; (y < SdfSkyEnvironment.Size); y++) {
            for (var x = 0; (x < SdfSkyEnvironment.Size); x++) {
                if (included(SdfSkyEnvironment.Direction(x: x, y: y))) {
                    count++;
                }
            }
        }

        return count;
    }
    private static SdfSky Lit<T>(T parameters, bool withBackdrop = false) where T : unmanaged, ISdfSkyKind {
        var sky = new SdfSky();

        sky.ClearLayers();
        if (withBackdrop) {
            // Keep a threshold's partial opacity observable (the noise's coverage, the clouds' thickness) while avoiding a
            // near-zero output-ULP oracle: over black, a texel the threshold barely opens holds a subnormal half whose one
            // step lies below the float rounding of the fractal sum it thresholds.
            var backdrop = new SdfSkyGradient { Count = 1u, Color0 = new Vector3(value: .25f) };

            sky.Add(label: "backdrop", parameters: backdrop, visibility: SdfSkyVisibility.Lighting);
        }
        sky.Add(parameters, "lit", visibility: SdfSkyVisibility.Lighting);
        return sky;
    }
    private static SdfSky Backdrop() {
        var sky = new SdfSky();
        var gradient = new SdfSkyGradient { Count = 2u };

        gradient.SetStop(color: new Vector3(x: 400f, y: 500f, z: 700f), elevation: -1f, index: 0);
        gradient.SetStop(color: new Vector3(x: 1000f, y: 1300f, z: 2000f), elevation: 1f, index: 1);
        sky.Add(label: "gradient", parameters: gradient, visibility: SdfSkyVisibility.Both);
        return sky;
    }
    private static SdfSky Panels() {
        var sky = Backdrop();

        sky.Add(new SdfSkyPanel { Direction = Vector3.UnitY, Size = new Vector2(x: .2f, y: .6f), Color = new Vector3(x: 1f, y: .5f, z: .2f), Intensity = 2f, Blur = .1f }, "key", blend: SdfSkyBlend.Add, visibility: SdfSkyVisibility.Lighting);
        sky.Add(new SdfSkyPanel { Direction = Vector3.UnitZ, Size = new Vector2(x: .4f, y: .1f), Color = Vector3.One, Intensity = .5f, Blur = .05f }, "fill", blend: SdfSkyBlend.Add, visibility: SdfSkyVisibility.Lighting);
        return sky;
    }
    // A sky of four stops, a bright disc on the default sun and clouds over most of it.
    private static SdfSky FourStops() {
        var sky = new SdfSky();
        var gradient = new SdfSkyGradient { Count = 4u };

        gradient.SetStop(color: new Vector3(x: 0.05f, y: 0.05f, z: 0.06f), elevation: -1f, index: 0);
        gradient.SetStop(color: new Vector3(x: 0.3f, y: 0.3f, z: 0.32f), elevation: -0.1f, index: 1);
        gradient.SetStop(color: new Vector3(x: 0.9f, y: 0.8f, z: 0.6f), elevation: 0.1f, index: 2);
        gradient.SetStop(color: new Vector3(x: 0.2f, y: 0.4f, z: 0.9f), elevation: 1f, index: 3);
        sky.ClearLayers();
        _ = sky.Add(label: "gradient", parameters: gradient, visibility: SdfSkyVisibility.Both);
        _ = sky.Add(blend: SdfSkyBlend.Add, label: "disc", parameters: new SdfSkyDisc { Intensity = 50f, Light = 0 }, visibility: SdfSkyVisibility.Both);
        _ = sky.Add(label: "clouds", parameters: new SdfSkyClouds { Coverage = 0.6f });

        return sky;
    }
    // A tilted sky frame, and over the default look a second gradient the lighting alone sees, turned and tilted, masked to
    // a soft cone and multiplied over the first.
    private static SdfSky Tilted() {
        var sky = Backdrop();
        sky.FrameUp = new Vector3(x: 0.3f, y: 0.9f, z: -0.2f);
        var tint = new SdfSkyGradient { Count = 2u };

        tint.SetStop(color: new Vector3(x: 1f, y: 0.6f, z: 0.3f), elevation: -0.5f, index: 0);
        tint.SetStop(color: new Vector3(x: 0.4f, y: 0.9f, z: 1f), elevation: 0.5f, index: 1);

        var index = sky.Add(blend: SdfSkyBlend.Multiply, label: "tint", opacity: 0.8f, parameters: tint, visibility: SdfSkyVisibility.Lighting);
        ref var layer = ref sky.LayerAt(index: index);

        layer.Rotation = SdfSkyLayer.RotationOf(tilt: 0.4d, turn: 1.1d);
        layer.Mask = SdfSkyMask.Cone;
        layer.MaskBand = new Vector4(x: 0f, y: 1f, z: 0f, w: MathF.Cos(x: 1.2f));
        layer.MaskSoftness = 0.2f;

        return sky;
    }
    // The spacing of half floats about a value: the step a rounding of a float evaluated in another order may move by.
    private static float HalfStep(float value) {
        var half = ((Half)value);

        return ((float)(BitConverter.UInt16BitsToHalf(value: ((ushort)(BitConverter.HalfToUInt16Bits(value: half) + 1))) - half));
    }
    // Runs the map and the reduction once over a sky and returns the map's and the coefficients' bytes and the counts.
    private static (byte[] Map, byte[] Coefficients, long Evaluations, long MapTexels, long ReduceTexels,
        byte[] Screens, long ScreenLoads, long ScreenWrites) Run(GpuDeviceServices services, string extension, SdfSkyBlock block,
        SdfSkyLayer[] layers, ReadOnlyMemory<byte> screenPixels = default, int screenWidth = 1, int screenHeight = 1,
        ReadOnlyMemory<byte> screenSeed = default) {
        var parameters = SdfWorldInterfaces.EnvironmentParameters;
        var layout = parameters.Layout.PipelineLayout(stages: GpuShaderStage.Compute);
        var blockBytes = new byte[parameters.SizeBytes];

        parameters.WriteExtent(block: blockBytes, height: SdfSkyEnvironment.Size, width: SdfSkyEnvironment.Size);

        var padded = new byte[((((((ulong)blockBytes.Length) + IGpuBindings.ConstantBufferAlignment) - 1UL) / IGpuBindings.ConstantBufferAlignment) * IGpuBindings.ConstantBufferAlignment)];
        var framePadded = new byte[((((((ulong)parameters.FrameBlockSizeBytes) + IGpuBindings.ConstantBufferAlignment) - 1UL) / IGpuBindings.ConstantBufferAlignment) * IGpuBindings.ConstantBufferAlignment)];
        // The map's row and the reduction's; both name the detail rows from DetailRow, where each lit layer counts its
        // evaluations in its own row, and the reduction evaluates none.
        var rows = new[] { 0u, 1u, 2u };

        IGpuComputePipeline Pipeline(IGpuShaderModule module, string name) =>
            services.PipelineFactory.Create(computeShaderModule: module, description: new GpuComputePipelineDescription(Bindings: [], Layout: layout, Name: name, PushConstantBinding: null), name: default);
        IGpuShaderModule Module(string stem) =>
            services.ShaderModuleFactory.Create(bytecode: File.ReadAllBytes(path: Path.Combine(path1: SdfKernelSet.DefaultDirectory, path2: (stem + extension))), stage: GpuShaderStage.Compute);

        using var mapModule = Module(stem: "sdf-sky-environment.comp");
        using var reduceModule = Module(stem: "sdf-sky-environment-reduce.comp");
        using var screenModule = Module(stem: "sdf-screen-emission.comp");
        using var mapPipeline = Pipeline(module: mapModule, name: "sdf-sky-environment-proof");
        using var reducePipeline = Pipeline(module: reduceModule, name: "sdf-sky-environment-reduce-proof");
        using var screenPipeline = Pipeline(module: screenModule, name: "sdf-screen-emission-proof");
        using var frame = services.BufferFactory.CreateHostVisible(data: framePadded, name: default, usage: GpuBufferUsage.Uniform);
        using var skyBuffer = services.BufferFactory.CreateHostVisible(data: MemoryMarshal.AsBytes(span: new[] { block }.AsSpan()), name: default, usage: GpuBufferUsage.Storage);
        using var layerBuffer = services.BufferFactory.CreateHostVisible(data: MemoryMarshal.AsBytes(span: layers.AsSpan()), name: default, usage: GpuBufferUsage.Storage);
        var mappingBytes = new byte[((SdfWorldTables.MaxScreenSurfaces * 7) * 16)];

        if (!screenPixels.IsEmpty) {
            // Three mapped/bound sources at a luminance of one nit a picture value: only screen zero has both acquired-image
            // and emission admission (screen one shows at no luminance).
            for (var screen = 0; (screen < 3); screen++) {
                BinaryPrimitives.WriteSingleLittleEndian(destination: mappingBytes.AsSpan(start: ((screen * 112) + 44)), value: 1f);
                BinaryPrimitives.WriteSingleLittleEndian(destination: mappingBytes.AsSpan(start: ((screen * 112) + 96)), value: 1f);
                BinaryPrimitives.WriteSingleLittleEndian(destination: mappingBytes.AsSpan(start: ((screen * 112) + 104)), value: ((screen == 1) ? 0f : 1f));
            }
            BinaryPrimitives.WriteUInt32LittleEndian(destination: blockBytes.AsSpan(start: ((int)parameters.BlockOffsetOf(member: SdfKernelInterfaces.ScreenEmissionMask))), value: 3u);
        }
        using var mappings = services.BufferFactory.CreateHostVisible(data: mappingBytes, name: default, usage: GpuBufferUsage.Storage);
        // The kernel's interface also declares the field program's tables (a shade program may read them); this law's
        // sky reads none, so each binds a zeroed buffer, as an unbound sampled image binds the filler view.
        using var fillerBuffer = services.BufferFactory.CreateHostVisible(data: new byte[256], name: default, usage: GpuBufferUsage.Storage);
        using var filler = services.SurfaceTransferFactory.CreateUpload();
        var fillerView = filler.Upload(pixels: (screenPixels.IsEmpty ? new byte[] { 0, 0, 0, 255 } : screenPixels),
            format: GpuPixelFormat.R8G8B8A8Unorm, width: ((uint)screenWidth), height: ((uint)screenHeight));
        var sampler = services.Bindings.CreateSampler();
        using var map = services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: SdfSkyEnvironment.MapBytes, usage: GpuBufferUsage.Storage);
        using var coefficients = services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: SdfSkyEnvironment.CoefficientBytes, usage: GpuBufferUsage.Storage);
        using var screens = services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: SdfScreenEmission.Bytes, usage: GpuBufferUsage.Storage);
        using var seed = (screenSeed.IsEmpty ? null : services.BufferFactory.CreateHostVisible(data: screenSeed.Span, name: default, usage: GpuBufferUsage.Storage));
        // Two pass rows, an unused row, then one detail row each of the sky's detail rows.
        using var counters = services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: ((ulong)(((DetailRow + SdfSkyDetails.InitialCapacity) + 1) * GpuKernelCounters.RowBytes)), usage: GpuBufferUsage.Storage);
        using var mapRead = services.BufferFactory.CreateReadback(name: default, sizeBytes: SdfSkyEnvironment.MapBytes);
        using var coefficientRead = services.BufferFactory.CreateReadback(name: default, sizeBytes: SdfSkyEnvironment.CoefficientBytes);
        using var screenRead = services.BufferFactory.CreateReadback(name: default, sizeBytes: SdfScreenEmission.Bytes);
        using var counterRead = services.BufferFactory.CreateReadback(name: default, sizeBytes: counters.SizeBytes);
        using var commands = services.CommandPoolFactory.Create(name: default);
        var pool = services.Bindings.CreatePool(name: default, sizes: ((GpuDescriptorPoolSizes.ForGroups(groups: layout.Groups) +
            GpuDescriptorPoolSizes.ForGroups(groups: layout.Groups)) + GpuDescriptorPoolSizes.ForGroups(groups: layout.Groups)));
        var blocks = new List<IGpuStorageBuffer>();

        try {
            uint Binding(string member) => SdfKernelInterfaces.BindingOf(layout: parameters.Layout, member: member);
            var buffers = new Dictionary<uint, IGpuBuffer> {
                [Binding(member: SdfKernelInterfaces.Sky)] = skyBuffer,
                [Binding(member: SdfKernelInterfaces.SkyLayers)] = layerBuffer,
                [Binding(member: SdfWorldPackage.ScreenMappings)] = mappings,
                [Binding(member: SdfKernelInterfaces.SkyEnvironment)] = map,
                [Binding(member: SdfKernelInterfaces.SkyEnvironmentWritten)] = map,
                [Binding(member: SdfKernelInterfaces.SkyCoefficientsWritten)] = coefficients,
                [Binding(member: SdfKernelInterfaces.ScreenEmissionWritten)] = screens,
                [Binding(member: ShaderWorkCounters.Buffer)] = counters,
            };
            // One frame set and one pass set per kernel, each pass block naming its kernel's counter row.
            var sets = new List<(uint Group, nint Set)>[3];

            for (var kernel = 0; (kernel < 3); kernel++) {
                BinaryPrimitives.WriteUInt32LittleEndian(destination: blockBytes.AsSpan(start: ((int)parameters.BlockOffsetOf(member: ShaderWorkCounters.Row))), value: rows[kernel]);
                BinaryPrimitives.WriteUInt32LittleEndian(destination: blockBytes.AsSpan(start: ((int)parameters.BlockOffsetOf(member: ShaderWorkCounters.DetailRow))), value: ((uint)(DetailRow + ((kernel == 2) ? SdfSkyDetails.InitialCapacity : 0))));
                blockBytes.CopyTo(array: padded, index: 0);

                var passBlock = services.BufferFactory.CreateHostVisible(data: padded, name: default, usage: GpuBufferUsage.Uniform);

                blocks.Add(item: passBlock);
                sets[kernel] = [];
                foreach (var group in parameters.Layout.Groups) {
                    var set = services.Bindings.AllocateSet(descriptorSetLayoutHandle: mapPipeline.GroupLayoutHandles[((int)group.Set)], name: default, poolHandle: pool);
                    var pass = (group.Group == ShaderInterfaceGroup.Pass);

                    sets[kernel].Add(item: (group.Set, set));
                    foreach (var binding in group.Bindings.Where(predicate: static binding => !binding.Pushed)) {
                        if (binding.Kind == GpuBindingKind.ConstantBuffer) {
                            var constants = (pass ? passBlock : frame);

                            services.Bindings.WriteConstantBuffer(arrayElement: 0, binding: binding.Binding, bufferHandle: constants.BufferHandle, bufferSize: constants.SizeBytes, descriptorSetHandle: set);
                        } else if (binding.Kind == GpuBindingKind.SampledImage) {
                            for (var element = 0u; (element < binding.Count); element++) {
                                services.Bindings.WriteSampledImage(arrayElement: element, binding: binding.Binding,
                                    descriptorSetHandle: set, imageViewHandle: fillerView);
                            }
                        } else if (binding.Kind == GpuBindingKind.Sampler) {
                            for (var element = 0u; (element < binding.Count); element++) {
                                services.Bindings.WriteSampler(arrayElement: element, binding: binding.Binding,
                                    descriptorSetHandle: set, samplerHandle: sampler);
                            }
                        } else {
                            var storage = (buffers.TryGetValue(key: binding.Binding, value: out var listed) ? listed : fillerBuffer);

                            services.Bindings.WriteBuffer(binding: binding.Binding, bufferHandle: storage.BufferHandle, bufferSize: storage.SizeBytes, descriptorSetHandle: set, elementStride: binding.ElementStride, kind: binding.Kind);
                        }
                    }
                }
            }

            var recorder = services.Recorder;
            var command = commands.CommandBufferHandle;

            void Barrier(IGpuBuffer buffer, GpuAccess source, GpuStage sourceStage, GpuAccess destination, GpuStage destinationStage) =>
                recorder.TransitionBuffer(bufferHandle: buffer.BufferHandle, commandBufferHandle: command, destinationAccessMask: destination, destinationStageMask: destinationStage, sourceAccessMask: source, sourceStageMask: sourceStage);
            void Dispatch(IGpuComputePipeline pipeline, List<(uint Group, nint Set)> kernelSets, uint groups, uint? rows = null) {
                recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, pipelineHandle: pipeline.Handle);
                foreach (var (group, set) in kernelSets) {
                    recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, descriptorSetHandle: set, group: group, pipelineLayoutHandle: pipeline.LayoutHandle);
                }
                recorder.Dispatch(commandBufferHandle: command, groupCountX: groups, groupCountY: (rows ?? groups), groupCountZ: 1);
            }

            recorder.BeginCommandBuffer(commandBufferHandle: command);
            Barrier(buffer: counters, destination: GpuAccess.TransferWrite, destinationStage: GpuStage.Transfer, source: GpuAccess.None, sourceStage: GpuStage.TopOfPipe);
            recorder.ClearStorageBuffer(bufferHandle: counters.BufferHandle, commandBufferHandle: command, sizeBytes: counters.SizeBytes);
            Barrier(buffer: counters, destination: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStage: GpuStage.ComputeShader, source: GpuAccess.TransferWrite, sourceStage: GpuStage.Transfer);
            Barrier(buffer: map, destination: GpuAccess.ShaderWrite, destinationStage: GpuStage.ComputeShader, source: GpuAccess.None, sourceStage: GpuStage.TopOfPipe);
            Barrier(buffer: coefficients, destination: GpuAccess.ShaderWrite, destinationStage: GpuStage.ComputeShader, source: GpuAccess.None, sourceStage: GpuStage.TopOfPipe);
            Dispatch(groups: (SdfSkyEnvironment.Size / 8), kernelSets: sets[0], pipeline: mapPipeline);
            Barrier(buffer: map, destination: GpuAccess.ShaderRead, destinationStage: GpuStage.ComputeShader, source: GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader);
            Dispatch(groups: 1u, kernelSets: sets[1], pipeline: reducePipeline);
            if (seed is not null) {
                // The host-coherent seed is written before submission and has no prior GPU access.
                Barrier(buffer: seed, destination: GpuAccess.TransferRead, destinationStage: GpuStage.Transfer, source: GpuAccess.None, sourceStage: GpuStage.TopOfPipe);
                Barrier(buffer: screens, destination: GpuAccess.CopyWrite, destinationStage: GpuStage.Transfer, source: GpuAccess.None, sourceStage: GpuStage.TopOfPipe);
                recorder.CopyBuffer(commandBufferHandle: command, sourceBufferHandle: seed.BufferHandle, destinationBufferHandle: screens.BufferHandle,
                    sizeBytes: screens.SizeBytes);
                Barrier(buffer: screens, destination: GpuAccess.ShaderWrite, destinationStage: GpuStage.ComputeShader, source: GpuAccess.CopyWrite, sourceStage: GpuStage.Transfer);
            } else {
                Barrier(buffer: screens, destination: GpuAccess.ShaderWrite, destinationStage: GpuStage.ComputeShader, source: GpuAccess.None, sourceStage: GpuStage.TopOfPipe);
            }
            Dispatch(groups: SdfWorldTables.MaxScreenSurfaces, rows: 1u, kernelSets: sets[2], pipeline: screenPipeline);
            foreach (var buffer in new IGpuBuffer[] { map, coefficients, screens, counters }) {
                Barrier(buffer: buffer, destination: GpuAccess.TransferRead, destinationStage: GpuStage.Transfer, source: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader);
            }
            recorder.CopyBuffer(commandBufferHandle: command, destinationBufferHandle: mapRead.BufferHandle, sizeBytes: map.SizeBytes, sourceBufferHandle: map.BufferHandle);
            recorder.CopyBuffer(commandBufferHandle: command, destinationBufferHandle: coefficientRead.BufferHandle, sizeBytes: coefficients.SizeBytes, sourceBufferHandle: coefficients.BufferHandle);
            recorder.CopyBuffer(commandBufferHandle: command, destinationBufferHandle: screenRead.BufferHandle, sizeBytes: screens.SizeBytes, sourceBufferHandle: screens.BufferHandle);
            recorder.CopyBuffer(commandBufferHandle: command, destinationBufferHandle: counterRead.BufferHandle, sizeBytes: counters.SizeBytes, sourceBufferHandle: counters.BufferHandle);
            foreach (var read in new IGpuBuffer[] { mapRead, coefficientRead, screenRead, counterRead }) {
                Barrier(buffer: read, destination: GpuAccess.HostRead, destinationStage: GpuStage.Host, source: GpuAccess.TransferWrite, sourceStage: GpuStage.Transfer);
            }
            recorder.EndCommandBuffer(commandBufferHandle: command);
            services.QueueSubmitter.SubmitAndWait(commandBufferHandles: [command]);

            var mapBytes = new byte[SdfSkyEnvironment.MapBytes];
            var coefficientBytes = new byte[SdfSkyEnvironment.CoefficientBytes];
            var screenBytes = new byte[SdfScreenEmission.Bytes];
            var counted = new byte[counters.SizeBytes];

            mapRead.Read(destination: mapBytes);
            coefficientRead.Read(destination: coefficientBytes);
            screenRead.Read(destination: screenBytes);
            counterRead.Read(destination: counted);

            // Each row holds the kernel kinds as 64-bit counts in GpuWork.KernelKinds order: steps, texels, then sky.
            long Count(int row, int kind) => BinaryPrimitives.ReadInt64LittleEndian(source: counted.AsSpan(start: ((row * GpuKernelCounters.RowBytes) + ((kind * GpuKernelCounters.CountWords) * sizeof(uint)))));

            Assert.Equal(expected: 0L, actual: Count(kind: 2, row: 0));
            Assert.Equal(expected: 0L, actual: Count(kind: 2, row: 1));
            // The unused row between the pass rows and the detail rows counts nothing.
            Assert.Equal(expected: 0L, actual: Count(kind: 1, row: 2));

            var evaluations = 0L;

            for (var row = DetailRow; (row < (DetailRow + SdfSkyDetails.InitialCapacity)); row++) {
                evaluations += Count(kind: 2, row: row);
            }

            return (mapBytes, coefficientBytes, evaluations, Count(kind: 1, row: 0), Count(kind: 1, row: 1), screenBytes,
                Count(kind: GpuWork.KernelKinds.IndexOf(GpuWork.SkyTextureLoads), row: (DetailRow + SdfSkyDetails.InitialCapacity)),
                Count(kind: 1, row: (DetailRow + SdfSkyDetails.InitialCapacity)));
        } finally {
            services.Bindings.DestroyPool(poolHandle: pool);
            services.Bindings.DestroySampler(samplerHandle: sampler);
            foreach (var passBlock in blocks) {
                passBlock.Dispose();
            }
        }
    }
}
