using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.Abstractions.Gpu;
using Puck.Hosting.Jobs;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.Testing;
using Xunit;
using Xunit.Sdk;

namespace Puck.World.Tests;

/// <summary>THE LAW: software GPU traversal reads the CPU scene's hierarchy and writes the same hit identities and
/// packed normals, with signed distances within a scene-scaled float tolerance. Near-tied valid triangles may differ;
/// hit/miss and all flags remain exact. Identity, mirrored and nonuniform instances share geometry; empty scenes,
/// back faces, open space, materials and near/far rays are all compared.</summary>
[SupportedOSPlatform("windows10.0.15063")]
[Trait("Category", "Gpu")]
public sealed class SdfMeshIrradianceTraceDeviceLawTests(ITestOutputHelper output) {
    // 64 rounding units covers the affine transforms, cross/dot products and division in this fixture's
    // well-conditioned transforms (maximum scale ratio 4.3). The plane intersection amplifies coordinate
    // error by 1/abs(n.d), so grazing rays get that explicit conditioning factor, not a distance-relative bound.
    private const float Roundoff = (64 * (1f / 8388608));

    // The CPU reference must be available even when the host would decline optional work.
    private readonly MemoryAccount m_reference = new(
        availablePhysicalBytes: static () => (2L << 30),
        installedPhysicalBytes: (4L << 30),
        lowMemorySignaled: static () => false,
        processUsage: static () => (0L, 0L)
    );

    [Fact]
    public void DirectXTracesTheCpuScene() {
        using var device = DirectXTestDevices.Hardware();

        Verify(device.Services, ".dxil");
    }
    [Fact]
    public void VulkanTracesTheCpuScene() {
        using var device = HeadlessVulkanDevice.Create(applicationName: nameof(SdfMeshIrradianceTraceDeviceLawTests));

        Verify(device.Services, ".spv");
    }

    private void Verify(GpuDeviceServices gpu, string extension) {
        // Device laws run serially. Model no spare room in the host without consuming the machine's RAM.
        MemoryAccount.Shared.SetHostBar(bytes: 0, includeAuthoring: true);
        try {
            VerifyTrace(extension: extension, gpu: gpu);
        } finally {
            MemoryAccount.Shared.SetHostBar(bytes: null);
        }
    }
    private void VerifyTrace(GpuDeviceServices gpu, string extension) {
        var mesh = Box();
        SdfMeshDraw[] draws = [
            new(identity: new object(), material: 2, mesh: mesh, objectToWorld: Matrix4x4.Identity),
            new(identity: new object(), material: 7, mesh: mesh, objectToWorld: ((Matrix4x4.CreateScale(xScale: 2, yScale: 0.7f, zScale: 3) * Matrix4x4.CreateRotationY(radians: 0.37f)) * Matrix4x4.CreateTranslation(xPosition: 5, yPosition: 2, zPosition: 1))),
            new(identity: new object(), material: 13, mesh: mesh, objectToWorld: ((Matrix4x4.CreateScale(xScale: -1, yScale: 3, zScale: 2) * Matrix4x4.CreateRotationZ(radians: 0.23f)) * Matrix4x4.CreateTranslation(xPosition: -4, yPosition: 0, zPosition: -2))),
        ];
        var origins = new List<Vector4>();

        for (var x = -7; (x <= 7); x += 2) {
            for (var y = -3; (y <= 5); y += 2) {
                for (var z = -7; (z <= 7); z += 2) { origins.Add(item: new Vector4(w: 30, x: (x + 0.137f), y: (y + 0.271f), z: (z + 0.319f))); }
            }
        }
        origins.Add(item: new Vector4(w: 30, x: 0, y: 0, z: 0));
        origins.Add(item: new Vector4(w: 0.1f, x: 0, y: 3, z: 0));
        origins.Add(item: new Vector4(w: 1, x: 100, y: 100, z: 100));
        Compare(gpu, extension, draws, origins.ToArray());
        Compare(gpu, extension, [], origins.ToArray());
        Assert.ThrowsAny<XunitException>(testCode: () => Compare(gpu, extension, draws, origins.ToArray(), skipNode: true));
        output.WriteLine(message: $"{extension}: skipped top-level subtree rejected by the parity law.");
        Run(gpu, extension, OverdeepScene(), [0], [new(w: 10, x: 0, y: 0, z: -2)], extraCapacityWords: 64, expectFault: true);
        output.WriteLine(message: $"{extension}: malformed overdeep hierarchy counted by the stack assertion.");
        foreach (var geometry in new[] { false, true }) {
            Run(gpu, extension, CyclicScene(geometry: geometry), [0], [new(w: 10, x: 0, y: 0, z: -2)], expectFault: true);
            output.WriteLine(message: $"{extension}: single-child {(geometry ? "geometry" : "top")} cycle terminated and counted.");
        }
    }
    private static uint[] CyclicScene(bool geometry) {
        var words = new uint[64];

        words[0] = 1;
        Box(high: 1, low: -1, node: 1);
        if (geometry) {
            // One entry naming an instance at 32, a packed geometry node at 16 and its braid frame at 24: low corner -1,
            // one unit a step. Node 16 spans steps 0 to 2 (-1 to 1) and names itself as its first child; its second, at
            // 20, spans steps 1001 to 1002 (1000 to 1001), which no ray from the origin reaches.
            words[7] = (8u << SdfMeshProbeTrace.NodeCountBits) | 1u;
            words[8] = 32; words[9] = 16; words[10] = 24;
            words[(32 + SdfMeshProbeTrace.IdentityWord)] = 1;
            Packed(high: 2, low: 0, node: 16);
            Packed(high: 1002, low: 1001, node: 20);
            words[19] = (16u << SdfMeshProbeTrace.NodeCountBits);
            for (var axis = 0; (axis < 3); axis++) {
                words[(24 + axis)] = BitConverter.SingleToUInt32Bits(value: -1);
                words[(27 + axis)] = BitConverter.SingleToUInt32Bits(value: 1);
            }
        } else {
            words[7] = (1u << SdfMeshProbeTrace.NodeCountBits);
            Box(high: 1001, low: 1000, node: 8);
        }
        return words;

        void Box(int node, float low, float high) {
            for (var axis = 0; (axis < 3); axis++) {
                words[(node + axis)] = BitConverter.SingleToUInt32Bits(value: low);
                words[((node + 3) + axis)] = BitConverter.SingleToUInt32Bits(value: high);
            }
        }
        // A packed node whose three axes span the same steps (SdfMeshProbeTrace.PackedNodeWords).
        void Packed(int node, uint low, uint high) {
            words[node] = low | (low << 16);
            words[(node + 1)] = low | (high << 16);
            words[(node + 2)] = high | (high << 16);
        }
    }
    // Bypass the builder only in this negative control. Equal child boxes keep both children pending; near-first
    // ties descend the left spine until a push would overflow. No leaf or mesh entry is reached.
    private static uint[] OverdeepScene() {
        const int Levels = (SdfMeshProbeTrace.StackDepth + 1);
        var nodes = ((2 * Levels) + 1);
        var words = new uint[(1 + (nodes * SdfMeshProbeTrace.NodeWords))];

        words[0] = 1;
        for (var node = 0; (node < nodes); node++) {
            var at = (1 + (node * SdfMeshProbeTrace.NodeWords));

            for (var axis = 0; (axis < 3); axis++) {
                words[(at + axis)] = BitConverter.SingleToUInt32Bits(value: -1);
                words[((at + 3) + axis)] = BitConverter.SingleToUInt32Bits(value: 1);
            }
            words[(at + 6)] = 1;
        }
        for (var level = 0; (level < Levels); level++) {
            var node = ((level == 0) ? 0 : ((2 * level) - 1));
            var child = (1 + (((2 * level) + 1) * SdfMeshProbeTrace.NodeWords));

            words[((1 + (node * SdfMeshProbeTrace.NodeWords)) + 6)] = (((uint)child) << SdfMeshProbeTrace.NodeCountBits);
        }
        return words;
    }
    private void Compare(GpuDeviceServices gpu, string extension, SdfMeshDraw[] draws, Vector4[] origins, bool skipNode = false) {
        using var scene = SdfMeshIrradianceScene.Build(draws, account: m_reference);
        var placements = new Dictionary<SdfMesh, SdfMeshRegionMesh>();
        var layout = SdfMeshRegion.Plan(draws: draws, meshes: placements);
        var meshes = new uint[Math.Max(val1: 1, val2: layout.Words)];

        SdfMeshRegion.Write(draws, placements, layout, Enumerable.Repeat(1u, draws.Length).ToArray(), meshes, new uint[(draws.Length * SdfMeshRecord.EntryWords)]);
        var hierarchy = scene.ExportGpu(placements: placements);

        if (!skipNode) { CompareLightBits(extension: extension, gpu: gpu, hierarchy: hierarchy, meshes: meshes, origins: origins, scene: scene); }
        if (skipNode) { hierarchy[0] = (hierarchy[(hierarchy[0] + 6)] >> SdfMeshProbeTrace.NodeCountBits); }
        var (result, identities, placement) = Run(gpu, extension, hierarchy, meshes, origins);
        var maximumPlacement = 0f;
        var pushes = 0;
        var depth = new uint[SdfMeshIrradianceProbe.DepthWords];
        var expected = new uint[SdfMeshProbeDepth.HitWords];
        var hits = 0;
        var backFaces = 0;
        var ties = 0;
        var maximumError = 0f;
        var maximumBound = 0f;
        var sceneScale = draws.SelectMany(selector: draw => draw.Mesh.Positions.ToArray().Select(selector: p => Vector3.Transform(p, draw.FixedPlacement).Length())).DefaultIfEmpty(defaultValue: 1).Max();

        for (var probe = 0; (probe < origins.Length); probe++) {
            var origin = origins[probe];

            SdfMeshProbeDepth.TraceHits(scene, new Vector3(x: origin.X, y: origin.Y, z: origin.Z), origin.W, expected, out var backs);
            backFaces += backs;
            var row = placement.AsSpan(length: SdfMeshProbeTrace.PlacementWords, start: (probe * SdfMeshProbeTrace.PlacementWords));
            var centre = new Vector3(x: origin.X, y: origin.Y, z: origin.Z);

            if ((backs > (SdfMeshIrradianceProbe.InsideShare * SdfMeshProbeDepth.HitCount)) ||
                (SdfMeshProbeDepth.NearestHit(hits: expected) < SdfMeshIrradianceProbe.Clearance)) {
                var nearest = scene.TryNearestSurface(bakeHalfDiagonal: out _, normal: out var normal, point: centre, radius: 2f, surface: out var surface);

                Assert.Equal(nearest, (row[^1] != 0));
                if (nearest) {
                    var offset = ((surface + (normal * (1.25f * SdfMeshIrradianceProbe.Clearance))) - centre);
                    var trial = new Vector3(x: BitConverter.UInt32BitsToSingle(value: row[^4]), y: BitConverter.UInt32BitsToSingle(value: row[^3]), z: BitConverter.UInt32BitsToSingle(value: row[^2]));
                    var displacement = Vector3.Distance(value1: offset, value2: trial);

                    Assert.True(condition: (displacement <= 0.01f), userMessage: $"Probe {probe} at {centre} expected {offset} and got {trial}.");
                    maximumPlacement = Math.Max(val1: maximumPlacement, val2: displacement);
                    pushes++;
                }
            } else {
                Assert.Equal(0u, row[^1]);
                // Classify the same device hits on the CPU, isolating the sheet test from ray ties.
                SdfMeshProbeDepth.Surfaces(scene, centre, row[..SdfMeshProbeDepth.HitWords], origin.W, depth, sheets: true);
                var measured = row[SdfMeshProbeDepth.HitWords..^4];

                for (var i = 0; (i < SdfMeshProbeDepth.HitCount); i++) {
                    // The device's float-to-half conversion can choose the adjacent representable
                    // distance. The normal and the sign identifying a miss must match exactly.
                    Assert.Equal(depth[i] & 0xffff8000u, measured[i] & 0xffff8000u);
                    Assert.InRange((((int)(depth[i] & 0x7fffu)) - ((int)(measured[i] & 0x7fffu))), -1, 1);
                }
                for (var i = SdfMeshProbeDepth.HitCount; (i < depth.Length); i++) {
                    Assert.Equal(depth[i] & 0x10001u, measured[i] & 0x10001u);
                }
            }
            for (var texel = 0; (texel < SdfMeshProbeDepth.HitCount); texel++) {
                var word = (2 * texel);
                var at = ((probe * SdfMeshProbeDepth.HitWords) + word);
                var cpu = BitConverter.UInt32BitsToSingle(value: expected[word]);
                var device = BitConverter.UInt32BitsToSingle(value: result[at]);
                var label = $"{extension} probe {probe} texel {texel}: CPU {cpu}, GPU {device}";
                var cpuMiss = float.IsPositiveInfinity(f: cpu);
                var gpuMiss = float.IsPositiveInfinity(f: device);
                var point = new Vector3(x: origin.X, y: origin.Y, z: origin.Z);
                var direction = SdfMeshProbeDepth.RayDirections[texel];

                scene.Intersect(bakeHalfDiagonal: out _, direction: direction, distance: out _, instance: out var instance, material: out _, maximum: origin.W, normal: out var normal, origin: point, triangle: out var triangle);
                var gpuInstance = unchecked((int)identities[at]);
                var gpuTriangle = unchecked((int)identities[(at + 1)]);

                if (cpuMiss || gpuMiss) {
                    Assert.True(condition: (cpuMiss == gpuMiss), userMessage: label);
                    Assert.Equal(actual: gpuInstance, expected: instance);
                    Assert.Equal(actual: gpuTriangle, expected: triangle);
                    Assert.Equal(expected[(word + 1)], result[(at + 1)]);
                    continue;
                }
                hits++;
                var scale = MathF.Max(x: sceneScale, y: MathF.Max(x: origin.W, y: point.Length()));
                var tolerance = ((Roundoff * scale) / MathF.Abs(x: Vector3.Dot(vector1: normal, vector2: direction)));

                maximumBound = MathF.Max(x: maximumBound, y: tolerance);
                maximumError = MathF.Max(x: maximumError, y: MathF.Abs(x: (cpu - device)));
                Assert.True(condition: (MathF.Abs(x: (cpu - device)) <= tolerance), userMessage: $"{label}, bound {tolerance}");
                Assert.True(condition: (Vector3.Distance(value1: (point + (direction * MathF.Abs(x: cpu))), value2: (point + (direction * MathF.Abs(x: device)))) <= tolerance), userMessage: label);
                var packed = expected[(word + 1)];
                var signed = cpu;

                if ((instance != gpuInstance) || (triangle != gpuTriangle)) {
                    Assert.InRange(gpuInstance, 0, (draws.Length - 1));
                    var draw = draws[gpuInstance];

                    Assert.InRange(gpuTriangle, 0, (draw.Mesh.TriangleCount - 1));
                    // Reuse the CPU tracer on the claimed triangle alone: a close distance cannot excuse an
                    // unrelated identity, a missed triangle or an incorrect normal/material word.
                    var candidateMesh = new SdfMesh(positions: draw.Mesh.Positions.ToArray(), indices: draw.Mesh.Indices.Slice(length: 3, start: (3 * gpuTriangle)).ToArray());
                    using var candidateScene = SdfMeshIrradianceScene.Build([draw with { Mesh = candidateMesh }], account: m_reference);
                    var candidate = new uint[SdfMeshProbeDepth.HitWords];

                    SdfMeshProbeDepth.TraceHits(backFaces: out _, hits: candidate, maximum: origin.W, origin: point, scene: candidateScene);
                    signed = BitConverter.UInt32BitsToSingle(value: candidate[word]);
                    Assert.True(condition: (float.IsFinite(f: signed) && (MathF.Abs(x: (MathF.Abs(x: signed) - MathF.Abs(x: cpu))) <= tolerance)), userMessage: $"{label}: invalid tie {instance}/{triangle} vs {gpuInstance}/{gpuTriangle}");
                    packed = candidate[(word + 1)];
                    ties++;
                }
                Assert.Equal(actual: (device < 0), expected: (signed < 0));
                Assert.True(condition: (packed == result[(at + 1)]), userMessage: $"{label}: packed CPU {packed:x8}, GPU {result[(at + 1)]:x8}");
            }
        }
        if (draws.Length > 0) { Assert.True(condition: ((hits > 0) && (backFaces > 0))); }
        Assert.True(condition: (ties <= ((origins.Length * SdfMeshProbeDepth.HitCount) / 1000)), userMessage: $"Near ties must be below 0.1% of rays: {ties}");
        output.WriteLine(message: $"{extension}: {(origins.Length * SdfMeshProbeDepth.HitCount)} rays, {hits} hits, {backFaces} backs, {ties} ties, max error {maximumError:R} m, max bound {maximumBound:R} m, {pushes} clearance trials, maximum placement error {maximumPlacement:R} m.");
    }
    // Exercise the production any-hit door through the relight kernel's selected traced-light list.
    // Miss-only cached hits suppress shading: each entry is solely an exact segment visibility query.
    private void CompareLightBits(GpuDeviceServices gpu, string extension, SdfMeshIrradianceScene scene, uint[] hierarchy, uint[] meshes, Vector4[] origins) {
        const int LightCount = 32;
        const float Reach = 30;
        var inputs = new uint[(origins.Length * SdfMeshProbeRelight.InputWords)];
        var cache = new uint[(origins.Length * SdfMeshProbeRelight.CacheWords)];
        var work = new uint[(3 + origins.Length)];

        for (var probe = 0; (probe < origins.Length); probe++) {
            inputs[(probe * SdfMeshProbeRelight.InputWords)] = 1;
            inputs[((probe * SdfMeshProbeRelight.InputWords) + 3)] = ((uint)probe);
            work[(3 + probe)] = ((uint)probe);
            for (var ray = 0; (ray < SdfMeshProbeDepth.HitCount); ray++) {
                cache[(((probe * SdfMeshProbeRelight.CacheWords) + 2) + (2 * ray))] = 0x7f800000u;
            }
        }
        var rows = new Vector4[((SdfMeshProbeRelight.HeaderRows + SdfMeshProbeRelight.MaterialRows) + (LightCount * SdfMeshProbeRelight.LightRows))];

        rows[0] = new(w: Reach, x: 1, y: LightCount, z: 0);
        rows[9] = rows[10] = Vector4.One;
        for (var light = 0; (light < LightCount); light++) {
            var row = ((SdfMeshProbeRelight.HeaderRows + SdfMeshProbeRelight.MaterialRows) + (light * SdfMeshProbeRelight.LightRows));

            rows[row] = new(value: SdfMeshProbeDepth.RayDirections[light], w: 0);
            rows[(row + 3)] = new(w: 0, x: 1, y: light, z: 1);
        }
        using var owned = new GpuCreationScope();
        var layout = SdfWorldInterfaces.ProbeRelightLayout;
        var description = new GpuComputePipelineDescription(Bindings: [], Name: "sdf-probe-relight", PushConstantBinding: null,
            Layout: layout.PipelineLayout(stages: GpuShaderStage.Compute));
        var module = owned.Own(created: gpu.ShaderModuleFactory.Create(stage: GpuShaderStage.Compute,
            bytecode: File.ReadAllBytes(path: Path.Combine(path1: SdfKernelSet.DefaultDirectory, path2: ("sdf-probe-relight.comp" + extension)))));
        var pipeline = owned.Own(created: gpu.PipelineFactory.Create(computeShaderModule: module, description: description, name: default));
        var combineModule = owned.Own(created: gpu.ShaderModuleFactory.Create(stage: GpuShaderStage.Compute,
            bytecode: File.ReadAllBytes(path: Path.Combine(path1: SdfKernelSet.DefaultDirectory, path2: ("sdf-probe-combine.comp" + extension)))));
        var combine = owned.Own(created: gpu.PipelineFactory.Create(computeShaderModule: combineModule, description: description with { Name = "sdf-probe-combine" }, name: default));
        var cacheBuffer = Host(values: cache);
        var workBuffer = Host(values: work);
        var inputBuffer = Host(values: inputs);
        var payload = (origins.Length * SdfMeshProbeRelight.ResultWords);
        var resultReset = Host(values: new uint[((payload + 1) + ((origins.Length * SdfMeshProbeRelight.Slices) * SdfMeshProbeRelight.PartialWords))]);
        var resultBuffer = owned.Own(created: gpu.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: resultReset.SizeBytes, usage: GpuBufferUsage.Storage));
        var buffers = new Dictionary<string, IGpuBuffer> {
            [SdfKernelInterfaces.ProbeScene] = Host(values: hierarchy),
            [SdfWorldPackage.MeshRegion] = Host(values: meshes),
            [SdfKernelInterfaces.ProbeOrigins] = Host(values: origins),
            [SdfKernelInterfaces.ProbeDirections] = Host(values: SdfMeshProbeDepth.RayDirections.ToArray().Select(selector: static ray => new Vector4(value: ray, w: 0)).ToArray()),
            [SdfKernelInterfaces.ProbeLighting] = Host(values: rows),
            [SdfKernelInterfaces.ProbeInput] = inputBuffer,
            [SdfWorldPackage.MeshIrradiance] = Host(values: new uint[1]),
            [SdfKernelInterfaces.ProbeHitsWritten] = resultBuffer,
            [SdfKernelInterfaces.ProbeWorkWritten] = owned.Own(created: gpu.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: workBuffer.SizeBytes, usage: GpuBufferUsage.Storage)),
            [SdfKernelInterfaces.ProbeWork] = workBuffer,
            [SdfKernelInterfaces.ProbeCacheWritten] = owned.Own(created: gpu.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: cacheBuffer.SizeBytes, usage: GpuBufferUsage.Storage)),
            [SdfKernelInterfaces.ProbeCache] = cacheBuffer,
        };
        var pool = owned.Own(handle: gpu.Bindings.CreatePool(name: default, sizes: GpuDescriptorPoolSizes.ForGroups(description.Layout!.Groups)), release: gpu.Bindings.DestroyPool);
        var set = gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: pipeline.GroupLayoutHandles[((int)ShaderInterfaceGroup.Pass)], name: default, poolHandle: pool);

        foreach (var (name, buffer) in buffers) {
            var resource = SdfKernelInterfaces.ResourceOf(layout: layout, member: name);

            gpu.Bindings.WriteBuffer(set, resource.Binding, buffer.BufferHandle, buffer.SizeBytes,
                ((name is SdfKernelInterfaces.ProbeHitsWritten or SdfKernelInterfaces.ProbeWorkWritten or SdfKernelInterfaces.ProbeCacheWritten) ? GpuBindingKind.ReadWriteBuffer : GpuBindingKind.ReadOnlyBuffer),
                ((name is SdfKernelInterfaces.ProbeOrigins or SdfKernelInterfaces.ProbeDirections or SdfKernelInterfaces.ProbeLighting) ? 16u : 4u));
        }
        var readback = owned.Own(created: gpu.BufferFactory.CreateReadback(name: default, sizeBytes: resultBuffer.SizeBytes));
        var commands = owned.Own(created: gpu.CommandPoolFactory.Create(name: default));
        var recorder = gpu.Recorder;
        var command = commands.CommandBufferHandle;
        var result = new uint[(resultReset.SizeBytes / 4)];
        Span<byte> rootBasePush = stackalloc byte[sizeof(uint)];

        for (var batchFirst = 0; (batchFirst < LightCount); batchFirst += SdfMeshIrradianceProbe.TracedLights) {
            for (var probe = 0; (probe < origins.Length); probe++) {
                var selBase = ((probe * SdfMeshProbeRelight.InputWords) + SdfMeshProbeRelight.SelectedLightsWord);

                for (var w = 0; (w < SdfMeshIrradianceProbe.TracedLights); w++) {
                    inputs[(selBase + w)] = ((uint)((batchFirst + w) + 1));
                }
            }
            inputBuffer.Write<uint>(data: inputs);
            recorder.BeginCommandBuffer(commandBufferHandle: command);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: resultBuffer.BufferHandle,
                sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe,
                destinationAccessMask: GpuAccess.CopyWrite, destinationStageMask: GpuStage.Transfer);
            recorder.CopyBuffer(command, resultReset.BufferHandle, resultBuffer.BufferHandle, resultReset.SizeBytes);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: resultBuffer.BufferHandle,
                sourceAccessMask: GpuAccess.CopyWrite, sourceStageMask: GpuStage.Transfer,
                destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            recorder.BindPipeline(commandBufferHandle: command, bindPoint: GpuBindPoint.Compute, pipelineHandle: pipeline.Handle);
            recorder.BindDescriptorSet(commandBufferHandle: command, bindPoint: GpuBindPoint.Compute, descriptorSetHandle: set,
                group: ((uint)ShaderInterfaceGroup.Pass), pipelineLayoutHandle: pipeline.LayoutHandle);
            // ExportGpu lays its root words at word zero: the root word base the kernel is pushed.
            recorder.PushConstants(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, data: rootBasePush, offset: 0, pipelineLayoutHandle: pipeline.LayoutHandle, stageFlags: GpuShaderStage.Compute);
            recorder.Dispatch(commandBufferHandle: command, groupCountX: ((uint)(origins.Length * SdfMeshProbeRelight.Slices)), groupCountY: 1, groupCountZ: 1);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: resultBuffer.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            recorder.BindPipeline(commandBufferHandle: command, bindPoint: GpuBindPoint.Compute, pipelineHandle: combine.Handle);
            recorder.BindDescriptorSet(commandBufferHandle: command, bindPoint: GpuBindPoint.Compute, descriptorSetHandle: set,
                group: ((uint)ShaderInterfaceGroup.Pass), pipelineLayoutHandle: combine.LayoutHandle);
            recorder.Dispatch(commandBufferHandle: command, groupCountX: ((uint)origins.Length), groupCountY: 1, groupCountZ: 1);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: resultBuffer.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.TransferRead, destinationStageMask: GpuStage.Transfer);
            recorder.CopyBuffer(command, resultBuffer.BufferHandle, readback.BufferHandle, resultBuffer.SizeBytes);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: readback.BufferHandle,
                sourceAccessMask: GpuAccess.CopyWrite, sourceStageMask: GpuStage.Transfer,
                destinationAccessMask: GpuAccess.HostRead, destinationStageMask: GpuStage.Host);
            recorder.EndCommandBuffer(commandBufferHandle: command);
            gpu.QueueSubmitter.SubmitAndWait(commandBufferHandles: [command]);
            readback.Read(MemoryMarshal.AsBytes(span: result.AsSpan()));
            Assert.Equal(0u, result[payload]);
            for (var probe = 0; (probe < origins.Length); probe++) {
                var position = new Vector3(x: origins[probe].X, y: origins[probe].Y, z: origins[probe].Z);

                for (var w = 0; (w < SdfMeshIrradianceProbe.TracedLights); w++) {
                    var light = (batchFirst + w);

                    Assert.True(condition: SdfMeshIrradianceProbe.TryUnpackLight(result[(((probe * SdfMeshProbeRelight.ResultWords) + 36) + w)], out var unpacked, out var visible));
                    Assert.Equal(actual: unpacked, expected: light);
                    Assert.Equal(scene.Unblocked(position, SdfMeshProbeDepth.RayDirections[light], Reach), visible);
                }
            }
        }
        output.WriteLine(message: $"{extension}: {(origins.Length * LightCount)} any-hit traced-light entries match CPU visibility exactly; zero stack overflow.");

        IGpuStorageBuffer Host<T>(T[] values) where T : unmanaged {
            var buffer = owned.Own(created: gpu.BufferFactory.CreateHostVisible(name: default,
                sizeBytes: ((ulong)(values.Length * Marshal.SizeOf<T>())), usage: GpuBufferUsage.Storage));

            buffer.Write<T>(data: values);
            return buffer;
        }
    }
    private static (uint[] Hits, uint[] Identities, uint[] Placement) Run(GpuDeviceServices gpu, string extension, uint[] scene, uint[] meshes, Vector4[] origins, int extraCapacityWords = 0, bool expectFault = false) {
        var layout = SdfWorldInterfaces.ProbeTraceLayout;
        var description = new GpuComputePipelineDescription(Bindings: [], Name: "sdf-probe-trace", PushConstantBinding: null,
            Layout: layout.PipelineLayout(stages: GpuShaderStage.Compute));
        using var module = gpu.ShaderModuleFactory.Create(stage: GpuShaderStage.Compute,
            bytecode: File.ReadAllBytes(path: Path.Combine(path1: SdfKernelSet.DefaultDirectory, path2: ("sdf-probe-trace.comp" + extension))));
        using var pipeline = gpu.PipelineFactory.Create(computeShaderModule: module, description: description, name: default);
        using var sceneBuffer = gpu.BufferFactory.CreateHostVisible(name: default, sizeBytes: (((ulong)scene.Length) * 4), usage: GpuBufferUsage.Storage);
        using var meshBuffer = gpu.BufferFactory.CreateHostVisible(name: default, sizeBytes: (((ulong)meshes.Length) * 4), usage: GpuBufferUsage.Storage);
        using var originBuffer = gpu.BufferFactory.CreateHostVisible(name: default, sizeBytes: (((ulong)origins.Length) * 32), usage: GpuBufferUsage.Storage);
        using var directionBuffer = gpu.BufferFactory.CreateHostVisible(name: default, sizeBytes: (((ulong)SdfMeshProbeDepth.HitCount) * 16), usage: GpuBufferUsage.Storage);
        var bytes = ((ulong)((origins.Length * SdfMeshProbeTrace.PlacementWords) * 4));
        var hitBytes = ((ulong)((origins.Length * SdfMeshProbeDepth.HitWords) * 4));
        using var output = gpu.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: ((bytes + 4) + (((ulong)extraCapacityWords) * 4)), usage: GpuBufferUsage.Storage);
        using var zero = gpu.BufferFactory.CreateHostVisible(name: default, sizeBytes: 4, usage: GpuBufferUsage.Storage);

        zero.Write<uint>(data: [0]);
        using var identities = gpu.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: hitBytes, usage: GpuBufferUsage.Storage);
        using var readback = gpu.BufferFactory.CreateReadback(name: default, sizeBytes: ((bytes + hitBytes) + 4));
        using var commands = gpu.CommandPoolFactory.Create(name: default);
        var pool = gpu.Bindings.CreatePool(name: default, sizes: GpuDescriptorPoolSizes.ForGroups(description.Layout!.Groups));

        try {
            sceneBuffer.Write<uint>(data: scene);
            meshBuffer.Write<uint>(data: meshes);
            originBuffer.Write<Vector4>(data: origins);
            originBuffer.Write<Vector4>(data: origins.Select(selector: o => new Vector4(w: 0, x: o.W, y: 1, z: (expectFault ? 0 : 2))).ToArray(), destinationOffsetBytes: (((ulong)origins.Length) * 16));
            var directions = SdfMeshProbeDepth.RayDirections.ToArray().Select(selector: v => new Vector4(value: v, w: 0)).ToArray();

            directionBuffer.Write<Vector4>(data: directions);
            var set = gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: pipeline.GroupLayoutHandles[((int)ShaderInterfaceGroup.Pass)], name: default, poolHandle: pool);

            Bind(buffer: sceneBuffer, name: SdfKernelInterfaces.ProbeScene);
            Bind(buffer: meshBuffer, name: SdfWorldPackage.MeshRegion);
            Bind(buffer: originBuffer, name: SdfKernelInterfaces.ProbeOrigins);
            Bind(buffer: directionBuffer, name: SdfKernelInterfaces.ProbeDirections);
            Bind(buffer: output, name: SdfKernelInterfaces.ProbeHitsWritten);
            Bind(buffer: identities, name: SdfKernelInterfaces.ProbeIdentitiesWritten);
            var recorder = gpu.Recorder;
            var command = commands.CommandBufferHandle;

            recorder.BeginCommandBuffer(commandBufferHandle: command);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: output.BufferHandle,
                sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe,
                destinationAccessMask: GpuAccess.CopyWrite, destinationStageMask: GpuStage.Transfer);
            recorder.CopyBuffer(command, zero.BufferHandle, output.BufferHandle, 4, destinationOffsetBytes: bytes);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: output.BufferHandle,
                sourceAccessMask: GpuAccess.CopyWrite, sourceStageMask: GpuStage.Transfer,
                destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: identities.BufferHandle,
                sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe,
                destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, pipelineHandle: pipeline.Handle);
            recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, descriptorSetHandle: set, group: ((uint)ShaderInterfaceGroup.Pass), pipelineLayoutHandle: pipeline.LayoutHandle);
            recorder.PushConstants(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, data: stackalloc byte[sizeof(uint)], offset: 0, pipelineLayoutHandle: pipeline.LayoutHandle, stageFlags: GpuShaderStage.Compute);
            recorder.Dispatch(commandBufferHandle: command, groupCountX: ((uint)origins.Length), groupCountY: 1, groupCountZ: 1);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: output.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.TransferRead, destinationStageMask: GpuStage.Transfer);
            recorder.CopyBuffer(commandBufferHandle: command, sourceBufferHandle: output.BufferHandle, destinationBufferHandle: readback.BufferHandle, sizeBytes: (bytes + 4));
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: identities.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.TransferRead, destinationStageMask: GpuStage.Transfer);
            recorder.CopyBuffer(commandBufferHandle: command, sourceBufferHandle: identities.BufferHandle, destinationBufferHandle: readback.BufferHandle, sizeBytes: hitBytes, destinationOffsetBytes: (bytes + 4));
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: readback.BufferHandle,
                sourceAccessMask: GpuAccess.CopyWrite, sourceStageMask: GpuStage.Transfer,
                destinationAccessMask: GpuAccess.HostRead, destinationStageMask: GpuStage.Host);
            recorder.EndCommandBuffer(commandBufferHandle: command);
            gpu.QueueSubmitter.SubmitAndWait(commandBufferHandles: [command]);
            var words = (origins.Length * SdfMeshProbeTrace.PlacementWords);
            var hits = new uint[(origins.Length * SdfMeshProbeDepth.HitWords)];
            var result = new uint[((words + hits.Length) + 1)];

            readback.Read(MemoryMarshal.AsBytes(span: result.AsSpan()));
            if (expectFault) { Assert.InRange(result[words], 1u, ((uint)(origins.Length * SdfMeshProbeDepth.HitCount))); } else { Assert.Equal(0u, result[words]); }
            for (var i = 0; (i < origins.Length); i++) {
                result.AsSpan(length: SdfMeshProbeDepth.HitWords, start: (i * SdfMeshProbeTrace.PlacementWords)).CopyTo(destination: hits.AsSpan(start: (i * SdfMeshProbeDepth.HitWords)));
            }
            return (hits, result[(words + 1)..], result[..words]);

            void Bind(string name, IGpuBuffer buffer) {
                var resource = SdfKernelInterfaces.ResourceOf(layout: layout, member: name);

                gpu.Bindings.WriteBuffer(binding: resource.Binding, bufferHandle: buffer.BufferHandle, bufferSize: buffer.SizeBytes,
                    descriptorSetHandle: set, elementStride: ((resource.Member.Name is SdfKernelInterfaces.ProbeOrigins or SdfKernelInterfaces.ProbeDirections) ? 16u : ((name == SdfKernelInterfaces.ProbeIdentitiesWritten) ? 8u : 4u)),
                    kind: ((name is SdfKernelInterfaces.ProbeHitsWritten or SdfKernelInterfaces.ProbeIdentitiesWritten) ? GpuBindingKind.ReadWriteBuffer : GpuBindingKind.ReadOnlyBuffer));
            }
        } finally { gpu.Bindings.DestroyPool(poolHandle: pool); }
    }
    private static SdfMesh Box() {
        Vector3[] positions = [new(x: -1, y: -1, z: -1), new(x: 1, y: -1, z: -1), new(x: 1, y: 1, z: -1), new(x: -1, y: 1, z: -1), new(x: -1, y: -1, z: 1), new(x: 1, y: -1, z: 1), new(x: 1, y: 1, z: 1), new(x: -1, y: 1, z: 1)];
        uint[] indices = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2, 0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5];

        return new SdfMesh(indices: indices, positions: positions);
    }
}
