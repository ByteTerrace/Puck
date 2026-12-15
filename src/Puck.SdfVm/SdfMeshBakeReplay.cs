using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Shaders;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

/// <summary>
/// Replays the geometry kernel or the gradient and surface kernels on a captured dispatch
/// (<see cref="SdfMeshBakeCapture"/>) and compares the answers to the CPU oracle. Every buffer the
/// kernels read is the captured one, bound where the bake interface (<see cref="SdfWorldInterfaces.MeshBakeLayout"/>)
/// places it; every other member binds a zeroed buffer, a cleared 1×1 image or a nearest sampler, which the kernels do
/// not read except the glyph atlas a glyph's lattice samples (the capture's note says whether the World bound one), and
/// no lattice the CPU answers holds a glyph.
/// </summary>
public static partial class SdfMeshBakeReplay {
    // The bytes of each buffer a member the kernel does not read binds, and of the work counters, which the captured
    // pass block disables.
    private const ulong FillerBytes = 1UL << 16;
    // The poisoned tail after each buffer's bound range.
    private const ulong PoisonBytes = 1UL << 20;

    /// <summary>Dispatches the captured batch's kernel or kernel pair and reads back the samples they wrote.</summary>
    /// <param name="services">The device's services.</param>
    /// <param name="capture">The captured batch.</param>
    /// <param name="bytecode">The bytecode of <see cref="SdfMeshBakeCapture.Kernel"/> for the device's backend.</param>
    /// <param name="surface">The surface kernel's bytecode for a field batch, null for a geometry packet.</param>
    /// <param name="poison">The word every buffer the kernels read is followed by, past the range bound to it, so a read
    /// past a binding's end reads it; <see langword="null"/> allocates each buffer at its bound size alone.</param>
    /// <returns>The samples, in the capture's <see cref="SdfMeshBakeCapture.DeviceSamples"/> layout; a lattice the kernels
    /// do not write (one without gradients) reads zero.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="capture"/>,
    /// <paramref name="bytecode"/> or a field batch's <paramref name="surface"/> is null.</exception>
    /// <exception cref="InvalidDataException">The capture lacks a section the dispatch reads.</exception>
    public static byte[] Run(GpuDeviceServices services, SdfMeshBakeCapture capture, byte[] bytecode, byte[]? surface = null, uint? poison = null) {
        ArgumentNullException.ThrowIfNull(argument: services);
        ArgumentNullException.ThrowIfNull(argument: capture);
        ArgumentNullException.ThrowIfNull(argument: bytecode);
        var replay = capture.Kernel;
        var field = replay == SdfKernel.MeshBakeGradient;
        if (field) { ArgumentNullException.ThrowIfNull(surface); }

        var layout = SdfWorldInterfaces.MeshBakeLayout;
        var description = SdfWorldTables.PipelineLayouts.Specs[(int)replay].Description;
        var sampleBytes = (ulong)capture[SdfMeshBakeCapture.DeviceSamples].LongLength;
        var groups = BinaryPrimitives.ReadUInt32LittleEndian(source: capture[SdfMeshBakeCapture.Groups]);
        var owned = new List<IDisposable>();
        var bindings = services.Bindings;
        var sampler = (nint)0;
        var pool = (nint)0;

        // The bytes each buffer binds, which a poisoned buffer's allocation runs past.
        var bound = new Dictionary<IGpuBuffer, ulong>(comparer: ReferenceEqualityComparer.Instance);

        IGpuStorageBuffer Upload(byte[] bytes, string part) {
            var size = Math.Max(val1: (ulong)bytes.LongLength, val2: 16UL);
            var buffer = services.BufferFactory.CreateHostVisible(name: Name(part: part), sizeBytes: (size + ((poison is null) ? 0UL : PoisonBytes)), usage: GpuBufferUsage.Storage);

            owned.Add(item: buffer);
            bound[buffer] = size;
            buffer.Write<byte>(data: bytes);
            if (poison is { } word) {
                var tail = new uint[((buffer.SizeBytes - (ulong)bytes.LongLength) / sizeof(uint))];

                Array.Fill(array: tail, value: word);
                buffer.Write<uint>(data: tail, destinationOffsetBytes: (ulong)bytes.LongLength);
            }
            return buffer;
        }

        try {
            var buffers = new Dictionary<string, IGpuBuffer>(comparer: StringComparer.Ordinal) {
                [SdfWorldPackage.MeshBakePoints] = Upload(capture[SdfMeshBakeCapture.Points], "points"),
                [ShaderWorkCounters.Buffer] = Upload(new byte[FillerBytes], "work-counters"),
            };
            if (field) {
                buffers[SdfWorldPackage.ProgramWords] = Upload(capture[SdfMeshBakeCapture.ProgramWords], "program-words");
                buffers[SdfWorldPackage.DynamicTransforms] = Upload(capture[SdfMeshBakeCapture.DynamicTransforms], "dynamic-transforms");
                buffers[SdfWorldPackage.SampledValues] = Upload(capture[SdfMeshBakeCapture.SampledValues], "sampled-values");
                buffers[SdfWorldPackage.InstanceMasks] = Upload(capture[SdfMeshBakeCapture.InstanceMasks], "instance-masks");
            }
            var samples = services.BufferFactory.CreateHostVisible(name: Name(part: "samples"), sizeBytes: Math.Max(val1: sampleBytes, val2: 16UL), usage: GpuBufferUsage.Storage);

            var readback = services.BufferFactory.CreateReadback(name: Name(part: "samples readback"), sizeBytes: Math.Max(val1: sampleBytes, val2: 16UL));

            owned.Add(item: samples);
            owned.Add(item: readback);
            samples.Write<byte>(data: new byte[samples.SizeBytes]);
            buffers[SdfWorldPackage.MeshBakeSamplesWritten] = samples;

            var filler = Upload(bytes: new byte[FillerBytes], part: "filler");
            // A constant buffer's view is a whole number of 256-byte rows.
            var passBlock = capture[SdfMeshBakeCapture.PassBlock];
            var block = Upload(bytes: [.. passBlock, .. new byte[((passBlock.Length + 255) & ~255) - passBlock.Length]], part: "pass-block");
            var image = services.ImageFactory.Create(format: GpuPixelFormat.R8G8B8A8Unorm, height: 1, name: Name(part: "image-filler"), usage: (GpuImageUsage.Sampled | GpuImageUsage.Storage), width: 1);

            owned.Add(item: image);
            sampler = bindings.CreateSampler(filter: GpuSamplerFilter.Nearest);
            pool = bindings.CreatePool(name: Name(part: "sets"), sizes: GpuDescriptorPoolSizes.ForGroups(groups: [.. description.Layout!.Groups]));

            using var module = services.ShaderModuleFactory.Create(bytecode: bytecode, stage: GpuShaderStage.Compute);
            using var pipeline = services.PipelineFactory.Create(computeShaderModule: module, description: description, name: Name(part: SdfKernelSet.StemOf(replay)));
            using var surfaceModule = field ? services.ShaderModuleFactory.Create(bytecode: surface!, stage: GpuShaderStage.Compute) : null;
            using var surfacePipeline = surfaceModule is null ? null : services.PipelineFactory.Create(computeShaderModule: surfaceModule, description: description, name: Name(part: "surface"));
            using var commands = services.CommandPoolFactory.Create(name: Name(part: "commands"));
            var recorder = services.Recorder;
            var command = commands.CommandBufferHandle;
            var sets = new List<(uint Set, nint Handle)>();

            foreach (var group in layout.Groups) {
                var set = bindings.AllocateSet(descriptorSetLayoutHandle: pipeline.GroupLayoutHandles[((int)group.Set)], name: Name(part: $"set {group.Set}"), poolHandle: pool);

                sets.Add(item: (group.Set, set));
                if (group.BlockTypeName is not null) {
                    var blockBuffer = ((group.Group == ShaderInterfaceGroup.Pass) ? block : filler);

                    bindings.WriteConstantBuffer(arrayElement: 0, binding: group.Bindings[0].Binding, bufferHandle: blockBuffer.BufferHandle, bufferSize: Math.Min(val1: blockBuffer.SizeBytes, val2: ((group.BlockSizeBytes + 255UL) & ~255UL)), descriptorSetHandle: set);
                }
                foreach (var resource in group.Resources) {
                    var count = group.Bindings.First(predicate: binding => (binding.Binding == resource.Binding)).Count;

                    for (var element = 0U; (element < Math.Max(val1: count, val2: 1U)); element++) {
                        switch (resource.Kind) {
                            case GpuBindingKind.ReadOnlyBuffer or GpuBindingKind.ReadWriteBuffer:
                                var buffer = buffers.GetValueOrDefault(key: resource.Member.Name, defaultValue: filler);

                                bindings.WriteBuffer(arrayElement: element, binding: resource.Binding, bufferHandle: buffer.BufferHandle, bufferSize: bound.GetValueOrDefault(key: buffer, defaultValue: buffer.SizeBytes), descriptorSetHandle: set,
                                    elementStride: (resource.Member.Structure?.SizeBytes ?? resource.Member.Type!.Value.SizeBytes()), kind: resource.Kind);
                                break;
                            case GpuBindingKind.ConstantBuffer:
                                bindings.WriteConstantBuffer(arrayElement: element, binding: resource.Binding, bufferHandle: filler.BufferHandle, bufferSize: filler.SizeBytes, descriptorSetHandle: set);
                                break;
                            case GpuBindingKind.SampledImage:
                                bindings.WriteSampledImage(arrayElement: element, binding: resource.Binding, descriptorSetHandle: set, imageViewHandle: image.ImageViewHandle);
                                break;
                            case GpuBindingKind.StorageImage:
                                bindings.WriteStorageImage(arrayElement: element, binding: resource.Binding, descriptorSetHandle: set, imageViewHandle: image.ImageViewHandle);
                                break;
                            case GpuBindingKind.Sampler:
                                bindings.WriteSampler(arrayElement: element, binding: resource.Binding, descriptorSetHandle: set, samplerHandle: sampler);
                                break;
                            default:
                                throw new NotSupportedException(message: $"The bake interface's member '{resource.Member.Name}' binds a {resource.Kind}, which the replay does not fill.");
                        }
                    }
                }
            }

            recorder.BeginCommandBuffer(commandBufferHandle: command);
            // The image is General for a storage binding and read as sampled there too, as the tables' fillers are.
            recorder.TransitionImageLayout(commandBufferHandle: command, destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), destinationStageMask: GpuStage.ComputeShader,
                imageHandle: image.ImageHandle, newLayout: GpuImageLayout.General, oldLayout: GpuImageLayout.Undefined, sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe);
            Dispatch(pipeline, groups);
            // Only a field batch has a second kernel. Its rows and the first kernel's are disjoint.
            if (surfacePipeline is not null) { Dispatch(surfacePipeline, SdfMeshBakeGpuWork.SurfaceGroups(groups)); }
            void Dispatch(IGpuComputePipeline kernel, uint count) {
                recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, pipelineHandle: kernel.Handle);
                foreach (var (group, set) in sets) {
                    recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, descriptorSetHandle: set, group: group, pipelineLayoutHandle: kernel.LayoutHandle);
                }
                recorder.Dispatch(commandBufferHandle: command, groupCountX: count, groupCountY: 1, groupCountZ: 1);
            }
            GpuReadbackCopy.Record(recorder: recorder, commandBuffer: command, source: samples, sourceAccess: GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader, destination: readback, sizeBytes: sampleBytes);
            recorder.EndCommandBuffer(commandBufferHandle: command);
            services.QueueSubmitter.SubmitAndWait(commandBufferHandles: [command]);

            var result = new byte[sampleBytes];

            readback.Read(destination: result);
            return result;
        } finally {
            if (pool != 0) { bindings.DestroyPool(poolHandle: pool); }
            if (sampler != 0) { bindings.DestroySampler(samplerHandle: sampler); }
            for (var index = (owned.Count - 1); (index >= 0); index--) { owned[index].Dispose(); }
        }
    }

    /// <summary>Compares a run with the CPU oracle. Geometry uses exact crossing masks or the double-precision
    /// dual solve on the captured planes. In a field batch each sample is checked where the CPU answered it. A sample
    /// mismatches when it is not finite, when its distance misses by more than <paramref name="distanceTolerance"/>, when
    /// it is an error sample (a distance of exactly +0 with a zero gradient where the CPU's is not), or when its
    /// gradient's direction misses the CPU's by more than its tolerance. Where the CPU's gradient is exact (the
    /// forward-mode walk, as the kernel's) that is <paramref name="gradientTolerance"/>; where it took the four taps
    /// (<see cref="SdfMeshBakeCapture.OracleTaps"/>) it is at least <see cref="SdfMeshCpuField.GradientDirectionBound"/>,
    /// the taps' own resolution, and near a crease their blend of two faces parts further from the kernel's one.</summary>
    /// <param name="capture">The captured batch.</param>
    /// <param name="samples">The run's samples, in the capture's layout.</param>
    /// <param name="distanceTolerance">The largest error in metres, by default 1 mm for fields and 0.1 mm for contours.</param>
    /// <param name="gradientTolerance">The largest distance between the two gradients' unit directions that matches where
    /// the CPU's gradient is exact.</param>
    /// <returns>The comparison.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="capture"/> or <paramref name="samples"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="samples"/> is not as long as the capture's samples.</exception>
    /// <exception cref="InvalidDataException">The capture lacks a section the comparison reads, or its taps section
    /// does not cover its lattices' samples.</exception>
    public static SdfMeshBakeReplayComparison Compare(SdfMeshBakeCapture capture, byte[] samples, double? distanceTolerance = null, float gradientTolerance = 0.05f) {
        ArgumentNullException.ThrowIfNull(argument: capture);
        ArgumentNullException.ThrowIfNull(argument: samples);

        if (capture.GeometryInfo is { } packet) {
            return CompareGeometry(capture, samples, packet, distanceTolerance ?? ContourTolerance);
        }
        var fieldTolerance = distanceTolerance ?? 1e-3f;
        var oracle = capture[SdfMeshBakeCapture.OracleSamples];
        var taps = capture[SdfMeshBakeCapture.OracleTaps];

        if (samples.Length != oracle.Length) { throw new ArgumentException(message: $"The run wrote {samples.Length} bytes where the capture holds {oracle.Length}.", paramName: nameof(samples)); }

        var rows = capture[SdfMeshBakeCapture.Lattices];
        var points = capture.Sections.GetValueOrDefault(key: SdfMeshBakeCapture.Points, defaultValue: []);
        var tappedTolerance = MathF.Max(x: gradientTolerance, y: SdfMeshCpuField.GradientDirectionBound);
        var (compared, mismatched, distances, gradients, nonFinite, errors, tapped, tappedGradients) = (0L, 0L, 0L, 0L, 0L, 0L, 0L, 0L);
        var (worstDistance, worstGradient, worstExactGradient) = (0f, 0f, 0f);
        var lattices = new List<string>();
        var first = 0;

        for (var row = 0; ((row + 20) <= rows.Length); row += 20) {
            var offset = BinaryPrimitives.ReadInt32LittleEndian(source: rows.AsSpan(start: row));
            var count = BinaryPrimitives.ReadInt32LittleEndian(source: rows.AsSpan(start: (row + 4)));
            var mode = BinaryPrimitives.ReadInt32LittleEndian(source: rows.AsSpan(start: (row + 8)));
            var answered = (BinaryPrimitives.ReadInt32LittleEndian(source: rows.AsSpan(start: (row + 12))) != 0);
            var selector = BinaryPrimitives.ReadInt32LittleEndian(source: rows.AsSpan(start: (row + 16)));
            var latticeFirst = first;

            first += count;
            if (!answered || ((mode & 3) != 3)) { continue; }
            if (first > taps.Length) { throw new InvalidDataException(message: $"The bake capture's '{SdfMeshBakeCapture.OracleTaps}' section holds {taps.Length} samples where its lattices hold at least {first}."); }

            // A gradient lattice's samples each follow the value plane with their gradient; a surface lattice's (mode four
            // set, SdfMeshBakeGpuWork.Capture) with their search's answer, which starts with the gradient at the root.
            var stride = (((mode & 4) != 0) ? (int)SdfEdgeRoot.AnswerWords : 3);
            var bytes = (count * (1 + stride) * sizeof(float));
            var device = MemoryMarshal.Cast<byte, float>(span: samples.AsSpan(start: offset, length: bytes));
            var cpu = MemoryMarshal.Cast<byte, float>(span: oracle.AsSpan(start: offset, length: bytes));
            var cpuTapped = taps.AsSpan(start: latticeFirst, length: count);
            var (missed, latticeTapped) = (0, 0);
            var (latticeWorst, worstAt) = (-1f, -1);
            Vector3 GradientOf(ReadOnlySpan<float> words, int local) {
                var at = (count + (stride * local));

                return new Vector3(x: words[at], y: words[at + 1], z: words[at + 2]);
            }

            for (var local = 0; (local < count); local++) {
                var (deviceGradient, cpuGradient) = (GradientOf(words: device, local: local), GradientOf(words: cpu, local: local));
                var distanceMiss = MathF.Abs(x: (device[local] - cpu[local]));
                var axisMiss = Vector3.Distance(value1: Direction(gradient: deviceGradient), value2: Direction(gradient: cpuGradient));
                var finite = (float.IsFinite(f: device[local]) && float.IsFinite(f: deviceGradient.X) && float.IsFinite(f: deviceGradient.Y) && float.IsFinite(f: deviceGradient.Z));
                var error = ((BitConverter.SingleToUInt32Bits(value: device[local]) == 0U) && (deviceGradient == Vector3.Zero) && (cpuGradient != Vector3.Zero));
                var exact = (cpuTapped[local] == 0);
                var gradientMissed = (!finite || !(axisMiss <= (exact ? gradientTolerance : tappedTolerance)));

                compared++;
                if (!exact) {
                    tapped++;
                    latticeTapped++;
                    if (gradientMissed) { tappedGradients++; }
                }
                if (!finite) { nonFinite++; }
                if (error) { errors++; }
                if (!finite || !(distanceMiss <= fieldTolerance)) { distances++; }
                if (gradientMissed) { gradients++; }
                if (!finite || error || !(distanceMiss <= fieldTolerance) || gradientMissed) {
                    mismatched++;
                    missed++;
                    if (!(axisMiss <= latticeWorst)) { (latticeWorst, worstAt) = (axisMiss, local); }
                }
                if (finite) {
                    worstDistance = MathF.Max(x: worstDistance, y: distanceMiss);
                    worstGradient = MathF.Max(x: worstGradient, y: axisMiss);
                    if (exact) { worstExactGradient = MathF.Max(x: worstExactGradient, y: axisMiss); }
                }
            }
            var line = string.Create(provider: CultureInfo.InvariantCulture, handler: $"selector={selector} samples={count} cpu-tapped={latticeTapped} mismatched={missed}");

            // The worst miss, where the point table holds the sample's point (a points lattice's run starts at its first
            // sample's row, SdfMeshBakeBatch.PointRuns), so a miss can be found in the field it came from.
            if (worstAt >= 0) {
                var pointAt = ((latticeFirst + worstAt) * 16);
                var at = (((pointAt + 16) <= points.Length) ? MemoryMarshal.Read<Vector4>(source: points.AsSpan(start: pointAt)) : new Vector4(value: float.NaN));

                line += string.Create(provider: CultureInfo.InvariantCulture,
                    handler: $" worst: sample={worstAt} point={at} device=({device[worstAt]:G6}, {GradientOf(words: device, local: worstAt)}) cpu=({cpu[worstAt]:G6}, {GradientOf(words: cpu, local: worstAt)}) tapped={(cpuTapped[worstAt] != 0)}");
            }
            lattices.Add(item: line);
        }

        return new SdfMeshBakeReplayComparison(
            Compared: compared,
            Mismatched: mismatched,
            DistanceMisses: distances,
            GradientMisses: gradients,
            NonFinite: nonFinite,
            ErrorSamples: errors,
            WorstDistance: worstDistance,
            WorstGradient: worstGradient,
            Tapped: tapped,
            TappedGradientMisses: tappedGradients,
            WorstExactGradient: worstExactGradient,
            Lattices: lattices
        );
    }

    // A gradient's unit direction, or zero for a zero gradient.
    private static Vector3 Direction(Vector3 gradient) {
        var length = gradient.Length();

        return ((length > 0f) ? (gradient / length) : Vector3.Zero);
    }
    private static GpuObjectName Name(string part) => new(index: GpuObjectName.NoIndex, owner: "mesh-bake-replay", part: part);
}

/// <summary>A replay's samples against the CPU's (<see cref="SdfMeshBakeReplay.Compare"/>).</summary>
/// <param name="Compared">The samples compared: every sample of every lattice the CPU answered.</param>
/// <param name="Mismatched">The samples that missed in any way <see cref="SdfMeshBakeReplay.Compare"/> counts.</param>
/// <param name="DistanceMisses">The samples whose distance missed or is not finite.</param>
/// <param name="GradientMisses">The samples whose gradient direction missed its tolerance or is not finite.</param>
/// <param name="NonFinite">The samples the device wrote a NaN or infinity in.</param>
/// <param name="ErrorSamples">The samples the device wrote as a distance of exactly +0 with a zero gradient where the
/// CPU's gradient is not zero.</param>
/// <param name="WorstDistance">The largest finite distance miss, in metres.</param>
/// <param name="WorstGradient">The largest finite distance between the two gradients' unit directions.</param>
/// <param name="Tapped">The compared samples whose CPU gradient took the four taps, judged within
/// <see cref="SdfMeshCpuField.GradientDirectionBound"/> at least.</param>
/// <param name="TappedGradientMisses">The gradient misses among <paramref name="Tapped"/>.</param>
/// <param name="WorstExactGradient">The largest finite distance between unit directions where the CPU's gradient is
/// exact.</param>
/// <param name="Lattices">One line a compared lattice: its selector, samples, the samples whose CPU gradient took the
/// taps, mismatches, and its worst gradient miss's point and both answers.</param>
public sealed record SdfMeshBakeReplayComparison(long Compared, long Mismatched, long DistanceMisses, long GradientMisses, long NonFinite, long ErrorSamples, float WorstDistance, float WorstGradient, long Tapped, long TappedGradientMisses, float WorstExactGradient, IReadOnlyList<string> Lattices) {
    /// <summary>Gets the geometry operation compared, or null for a field batch.</summary>
    public SdfGeometryKind? Geometry { get; init; }
}
