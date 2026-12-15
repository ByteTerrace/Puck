using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Sources;
using Puck.Hosting;
using Puck.Testing;

namespace Puck.Shaders.Tests;

// Uploaded sources: an external instance whose package registers an upload renders through a node running the one-pass
// conversion graph its descriptor names, the shipped kernel reading the region the upload writes through the node's host
// buffer port. The runtime declares the source's cadence and extent itself, so it converts once per completed tick
// however many instances read it, and never while none shows it.
public sealed partial class RenderGraphRuntimeLawTests {
    private const string Upload = "source.test";
    private const uint SourceExtent = 16;

    // A test source, and two views each showing it through one external version.
    private static (RenderGraphRuntime Runtime, FakeUpload Upload) SourceScene(FakePipelineGpu gpu, ImagePixelFormat format = ImagePixelFormat.B8G8R8A8Unorm) {
        var recorders = new Recorders();
        var upload = new FakeUpload(format: format);

        SourceConversionPackage.RegisterAll(packages: recorders.Registry);
        recorders.Registry.RegisterSource(
            factory: _ => upload,
            package: Upload
        );

        var set = Set(
            RenderGraphInstance.Source(
                name: "pattern",
                producer: "test"
            ),
            Instance(
                name: "left",
                reads: new RenderGraphRead(Producer: "pattern")
            ),
            Instance(
                name: "right",
                reads: new RenderGraphRead(Producer: "pattern")
            )
        );
        var runtime = Runtime(
            gpu,
            recorders,
            set,
            "left",
            null!,
            Graph(ScreensGraph(false, "screen"), ("screen", "pattern")),
            Graph(ScreensGraph(false, "screen"), ("screen", "pattern"))
        );

        return (runtime, upload);
    }
    // Produces one frame at a tick, both views showing the source whole.
    private static void Produce(RenderGraphRuntime runtime, long index, long tick, bool shown = true) {
        var frame = new RenderGraphFrame(
            DisplayHeight: Display,
            DisplayHertz: 60,
            DisplayWidth: Display,
            Footprints: (shown
                ? [
                    new RenderGraphFootprint(Consumer: "left", Height: 1.0, Producer: "pattern", Width: 1.0),
                    new RenderGraphFootprint(Consumer: "right", Height: 1.0, Producer: "pattern", Width: 1.0),
                ]
                : []),
            Index: index,
            Roots: [
                new RenderGraphRoot(Height: 1.0, Instance: "left", Width: 1.0),
                new RenderGraphRoot(Height: 1.0, Instance: "right", Width: 1.0),
            ],
            Tick: tick
        );

        _ = runtime.ProduceFrame(
            context: default,
            frame: in frame
        );
    }

    [Fact]
    public void ANamedViewWithAHeldUploadStandsUntilANewImageArrives() {
        var gpu = new FakePipelineGpu();
        var recorders = new Recorders();
        var viewing = new ReadingPackage(samples: true) { WatchUpload = true, Takes = true };
        var upload = new FakeUpload(ImagePixelFormat.B8G8R8A8Unorm);
        SourceConversionPackage.RegisterAll(recorders.Registry);
        recorders.Registry.RegisterSource(factory: _ => upload, package: Upload);
        recorders.Registry.Register(factory: viewing, package: Camera);
        using var runtime = Runtime(gpu, recorders, Set(
            RenderGraphInstance.Source(ReadSource, "test"),
            Instance(name: "view", reads: new RenderGraphRead(Producer: ReadSource))
        ), "view", null!, Graph(CameraGraph()));

        var index = 0L;
        var tick = 0L;
        void ProduceNamed() {
            var frame = new RenderGraphFrame(DisplayHeight: Display, DisplayHertz: 60, DisplayWidth: Display,
                Footprints: [new RenderGraphFootprint(Consumer: "view", Height: 1d, Producer: ReadSource, Width: 1d)],
                Index: index++, Named: ["view"], Roots: [new RenderGraphRoot(Height: 1d, Instance: "view", Width: 1d)], Tick: tick);
            _ = runtime.ProduceFrame(context: default, frame: in frame);
        }
        TestLiveness.Until(step: () => { ProduceNamed(); return viewing.Seen.Count > 0; });
        var draws = viewing.Seen.Count;
        var writes = upload.Writes;
        for (var i = 0; i < 12; i++) { ProduceNamed(); }
        Assert.Equal(draws, viewing.Seen.Count);
        Assert.Equal(writes, upload.Writes);
        tick++;
        ProduceNamed();
        Assert.Equal(draws + 1, viewing.Seen.Count);
        Assert.Equal(writes + 1, upload.Writes);
        ProduceNamed();
        Assert.Equal(draws + 1, viewing.Seen.Count);
    }

    [Fact]
    public void TwoConsumersOfOneSourceRunOneConversionPerTickCountedThroughItsWork() {
        var gpu = new FakePipelineGpu();

        var (runtime, upload) = SourceScene(gpu: gpu);

        using (runtime) {
            var source = runtime.Instances.IndexOf(name: "pattern");
            var index = 0L;

            Assert.Same(expected: upload, actual: runtime.Source(instance: source));
            Assert.Null(@object: runtime.Producer(instance: source));
            TestLiveness.Until(
                reason: () => "The source's conversion never built.",
                step: () => {
                    Produce(
                        index: index,
                        runtime: runtime,
                        tick: index
                    );
                    index++;

                    return runtime.IsSettled;
                }
            );

            var node = runtime.Node(instance: source);
            var submitted = node.FrameCounter;
            var writes = upload.Writes;
            var sample = new GpuWorkSample();

            // A new tick each frame: one conversion a frame, however many views read it, and each view binds its image.
            for (var frame = 0; (frame < 6); frame++, index++) {
                Produce(
                    index: index,
                    runtime: runtime,
                    tick: index
                );
                Assert.Equal(
                    actual: runtime.Latest!.Renders.Count(predicate: rendered => (rendered == source)),
                    expected: 1
                );
            }

            Assert.Equal(expected: (6UL, 6L), actual: ((node.FrameCounter - submitted), (upload.Writes - writes)));
            Assert.True(condition: runtime.Work(instance: source).TryReadCompleted(sample: sample));
            Assert.Equal(expected: [RenderGraphRuntime.SourceConversionPass, ShaderPipelineRenderNode.RegionCopiesPass], actual: sample.PassLabels.ToArray());
            Assert.True(condition: sample.TryGetPassCount(column: 0, pass: 0, value: out var dispatches));
            Assert.Equal(actual: dispatches, expected: 1L);

            // One tick held for three frames converts once, and a frame no view shows the source in converts nothing.
            submitted = node.FrameCounter;

            var held = index;

            for (var frame = 0; (frame < 3); frame++) {
                Produce(
                    index: index++,
                    runtime: runtime,
                    tick: held
                );
            }

            Produce(
                index: index,
                runtime: runtime,
                shown: false,
                tick: (held + 1)
            );
            Assert.Equal(expected: 1UL, actual: (node.FrameCounter - submitted));
        }
    }
    /// <summary>A capture of an uploaded source records the tick of the image its upload wrote: a render at a new tick,
    /// and a conversion made for the capture on a frame whose held tick schedules none, both serve the frame's tick.</summary>
    [Fact]
    public void ACaptureOfASourceRecordsTheTickItsUploadWroteTheImageFor() {
        var gpu = new FakePipelineGpu { ReadbackSupported = true };

        var (runtime, _) = SourceScene(gpu: gpu);

        using (runtime) {
            var index = 0L;

            TestLiveness.Until(
                reason: () => "The source's conversion never built.",
                step: () => {
                    Produce(
                        index: index,
                        runtime: runtime,
                        tick: index
                    );
                    index++;

                    return runtime.IsSettled;
                }
            );

            FrameCaptureResult CaptureAt(long tick) {
                var request = CaptureRequest();

                runtime.CaptureTarget(instance: "pattern").RequestCapture(request: request);
                Produce(
                    index: index++,
                    runtime: runtime,
                    tick: tick
                );
                Assert.True(condition: request.Completion.IsCompleted);

                var result = request.Completion.Result;

                Assert.Null(@object: result.Error);
                File.Delete(path: result.Path);

                return result;
            }

            var fresh = (index + 40L);

            Assert.Equal(expected: ((ulong)fresh), actual: CaptureAt(tick: fresh).Tick);
            // The same tick again schedules no conversion, so the capture converts once more for itself.
            Assert.Equal(expected: ((ulong)fresh), actual: CaptureAt(tick: fresh).Tick);
        }
    }
    [Fact]
    public void ASourcesGraphIsTheConversionItsDescriptorNamesOverItsRegion() {
        foreach (var (format, pass) in ((ReadOnlySpan<(ImagePixelFormat, string)>)[
            (ImagePixelFormat.B8G8R8A8Unorm, ImageSourceConversion.RgbaPass),
            (ImagePixelFormat.Indexed8, ImageSourceConversion.PalettePass),
            (ImagePixelFormat.Nv12, ImageSourceConversion.Nv12Pass),
            (ImagePixelFormat.R10G10B10A2Unorm, ImageSourceConversion.TransferPass),
            (ImagePixelFormat.R16G16B16A16Float, ImageSourceConversion.TransferPass),
        ])) {
            var recorders = new Recorders();

            SourceConversionPackage.RegisterAll(packages: recorders.Registry);
            recorders.Registry.RegisterSource(
                factory: _ => new FakeUpload(format: format),
                package: Upload
            );

            using (var runtime = Runtime(new FakePipelineGpu(), recorders, Set(RenderGraphInstance.Source(name: "pattern", producer: "test")), "pattern", new RenderGraphRuntimeGraph[1])) {
                var plan = runtime.Graph(instance: 0)!.Pipeline.Plan;
                var header = ImageSourceUploadLayout.HeaderOf(
                    color: ImageColorEncoding.Srgb,
                    format: format,
                    height: SourceExtent,
                    width: SourceExtent
                );
                var step = Assert.Single(collection: plan.Passes).Package!;

                Assert.Equal(expected: pass, actual: step.Package);
                Assert.Equal(
                    actual: plan.FindResource(name: RenderGraphPackageCatalog.SourceRegion)!.Declaration.SizeBytes,
                    expected: ((ulong)ImageSourceUploadLayout.ByteCount(header: in header))
                );
                Assert.Equal(
                    actual: ShaderPipelineRenderNode.ParseFormat(format: plan.FindResource(name: RenderGraphPackageCatalog.SourceImage)!.Declaration.Format),
                    expected: RenderGraphPackageCatalog.SourceFormatOf(package: pass)
                );

                // The kernels declare the region at binding 1 and the image at binding 2 of the pass group.
                var layout = ShaderPipelineParameterLayout.ForPackage(
                    config: null,
                    members: RenderGraphPackageCatalog.SourceMembers(format: RenderGraphPackageCatalog.SourceFormatOf(package: pass)),
                    package: pass
                );
                var bindings = layout.Layout.Groups.Single(predicate: static group => (group.Group == ShaderInterfaceGroup.Pass)).Resources.ToDictionary(
                    elementSelector: static resource => resource.Binding,
                    keySelector: static resource => resource.Member.Name
                );

                Assert.Equal(expected: (1U, 2U), actual: (bindings[RenderGraphPackageCatalog.SourceRegion], bindings[RenderGraphPackageCatalog.SourceImage]));
            }
        }
    }
    /// <summary>A source's conversion reads the paper white its packages were registered with from its pass block, written
    /// by the recorder on every frame it converts: the level an HDR source's luminance is converted relative to. The red
    /// leg is the default SDR white, which a host asking for 203 cd/m² must not read.</summary>
    [Fact]
    public void ASourcesConversionReadsTheHostsPaperWhiteFromItsPassBlock() {
        const double PaperWhite = 203.0;

        var gpu = new FakePipelineGpu {
            Recording = true,
        };
        var recorders = new Recorders();

        SourceConversionPackage.RegisterAll(
            packages: recorders.Registry,
            paperWhiteNits: PaperWhite
        );
        recorders.Registry.RegisterSource(
            factory: _ => new FakeUpload(format: ImagePixelFormat.R16G16B16A16Float),
            package: Upload
        );

        using var runtime = Runtime(gpu, recorders, Set(RenderGraphInstance.Source(name: "pattern", producer: "test")), "pattern", new RenderGraphRuntimeGraph[1]);

        var tick = 0L;

        TestLiveness.Until(
            reason: () => "The source never converted.",
            step: () => {
                tick++;

                var frame = new RenderGraphFrame(
                    DisplayHeight: Display,
                    DisplayHertz: 60,
                    DisplayWidth: Display,
                    Footprints: [],
                    Index: tick,
                    Roots: [new RenderGraphRoot(Height: 1.0, Instance: "pattern", Width: 1.0)],
                    Tick: tick
                );

                _ = runtime.ProduceFrame(
                    context: default,
                    frame: in frame
                );

                return (runtime.Node(instance: 0).FrameCounter > 0UL);
            }
        );

        var layout = ShaderPipelineParameterLayout.ForPackage(
            config: null,
            members: RenderGraphPackageCatalog.SourceMembers(format: RenderGraphPackageCatalog.SourceFormatOf(package: ImageSourceConversion.TransferPass)),
            package: ImageSourceConversion.TransferPass
        );
        var block = gpu.ConstantBlock(
            set: gpu.BoundSets.Last(predicate: static set => (set.Group == ((uint)ShaderInterfaceGroup.Pass))).Set,
            sizeBytes: ((int)layout.SizeBytes)
        );
        var read = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(source: block.AsSpan(start: ((int)layout.BlockOffsetOf(member: RenderGraphPackageCatalog.SourcePaperWhite))));

        Assert.Equal(actual: read, expected: ((float)PaperWhite));
        Assert.NotEqual(actual: read, expected: ((float)DisplayOutput.SdrWhiteNits));
    }
    /// <summary>On a device whose memory stages the source's region, the source's node leases the region-copy pipeline,
    /// records the region's copy ahead of the conversion, and the device-local buffer the conversion reads holds exactly
    /// the bytes the upload wrote, header and image, after every tick, under the model that runs the copy kernel.</summary>
    [Fact]
    public void AStagedSourceRegionReachesItsConversionByteExact() {
        var gpu = new UploadModelGpu();
        var recorders = new Recorders();
        var header = ImageSourceUploadLayout.HeaderOf(
            color: ImageColorEncoding.Srgb,
            format: ImagePixelFormat.B8G8R8A8Unorm,
            height: SourceExtent,
            width: SourceExtent
        );
        var byteCount = ImageSourceUploadLayout.ByteCount(header: in header);
        var expected = new byte[byteCount];

        ImageSourceUploadLayout.Write(
            header: in header,
            region: expected
        );
        SourceConversionPackage.RegisterAll(packages: recorders.Registry);
        recorders.Registry.RegisterSource(
            factory: _ => new FakeUpload(format: ImagePixelFormat.B8G8R8A8Unorm),
            package: Upload
        );

        Assert.Equal(
            actual: GpuResidency.Select(profile: gpu.MemoryProfile, byteCount: ((ulong)byteCount), readersInFlight: true),
            expected: GpuResidencyPolicy.Staged
        );

        using var runtime = Runtime(gpu, recorders, Set(RenderGraphInstance.Source(name: "pattern", producer: "test")), "pattern", new RenderGraphRuntimeGraph[1]);

        var tick = 0L;
        var converted = 0UL;

        // The graph installs and the copy pipeline builds on the thread pool, so frames run until three conversions have
        // been checked.
        TestLiveness.Until(
            reason: () => "The staged source never converted three times.",
            step: () => {
                tick++;

                var frame = new RenderGraphFrame(
                    DisplayHeight: Display,
                    DisplayHertz: 60,
                    DisplayWidth: Display,
                    Footprints: [],
                    Index: tick,
                    Roots: [new RenderGraphRoot(Height: 1.0, Instance: "pattern", Width: 1.0)],
                    Tick: tick
                );

                _ = runtime.ProduceFrame(
                    context: default,
                    frame: in frame
                );

                if (runtime.Node(instance: 0).FrameCounter == converted) {
                    return false;
                }

                converted = runtime.Node(instance: 0).FrameCounter;
                // FakeUpload writes the tick as the first image word.
                BitConverter.TryWriteBytes(destination: expected.AsSpan(start: ImageSourceUploadLayout.HeaderBytes), value: ((uint)tick));
                Assert.Equal(
                    actual: gpu.DeviceLocal(sizeBytes: ((ulong)byteCount)),
                    expected: expected
                );

                return (converted >= 3UL);
            }
        );
        Assert.True(condition: (gpu.UploadCopies > 1));

        // The region is the graph's host buffer port: its copy sets are the graph's one copy pool, stated and admitted
        // with the graph, and its buffers are the node's region bytes, which the live budget reports.
        var node = runtime.Node(instance: 0);
        var regionBytes = GpuRegion.BytesOf(
            byteCount: byteCount,
            policy: GpuResidencyPolicy.Staged,
            slotCount: ((int)RenderGraphRuntime.DefaultInFlightFrames)
        );

        Assert.Equal(
            actual: gpu.PoolsCreated,
            expected: ShaderPipelineRenderNode.DescriptorPools(
                inFlight: RenderGraphRuntime.DefaultInFlightFrames,
                plan: node.Plan!,
                preview: false,
                stagedRegions: 1
            )
        );
        Assert.Equal(expected: regionBytes, actual: node.RegionBytes);
        Assert.True(condition: (node.InstalledAccount.SteadyBytes >= regionBytes));
        Assert.Contains(
            actualString: LiveBudget(budget: new RenderGraphLiveBudget(), runtime: runtime),
            expectedSubstring: $" regions {regionBytes} bytes"
        );
    }
    /// <summary>On a device whose aperture rings the source's region, the region binds once the conversion graph installs,
    /// and is the one that graph's build made off the frame thread: every buffer of the region's size was created on
    /// another thread than the one producing frames.</summary>
    [Fact]
    public void ARingSourceRegionIsTheOneItsGraphsBuildMade() {
        var gpu = new FakePipelineGpu {
            MemoryProfile = new GpuMemoryProfile(
                CoherentUnifiedMemory: false,
                DeviceLocalBytes: (1UL << 30),
                HostVisibleDeviceLocalBytes: (1UL << 28),
                LargestDeviceLocalHeapBytes: (1UL << 30),
                UnifiedMemory: false
            ),
        };
        var recorders = new Recorders();
        var header = ImageSourceUploadLayout.HeaderOf(
            color: ImageColorEncoding.Srgb,
            format: ImagePixelFormat.B8G8R8A8Unorm,
            height: SourceExtent,
            width: SourceExtent
        );
        var byteCount = ImageSourceUploadLayout.ByteCount(header: in header);

        SourceConversionPackage.RegisterAll(packages: recorders.Registry);
        recorders.Registry.RegisterSource(
            factory: _ => new FakeUpload(format: ImagePixelFormat.B8G8R8A8Unorm),
            package: Upload
        );
        Assert.Equal(
            actual: GpuResidency.Select(profile: gpu.MemoryProfile, byteCount: ((ulong)byteCount), readersInFlight: true),
            expected: GpuResidencyPolicy.Ring
        );

        using var runtime = Runtime(gpu, recorders, Set(RenderGraphInstance.Source(name: "pattern", producer: "test")), "pattern", new RenderGraphRuntimeGraph[1]);

        var tick = 0L;
        var frames = Environment.CurrentManagedThreadId;

        TestLiveness.Until(
            reason: () => "The ring source never converted.",
            step: () => {
                tick++;

                var frame = new RenderGraphFrame(
                    DisplayHeight: Display,
                    DisplayHertz: 60,
                    DisplayWidth: Display,
                    Footprints: [],
                    Index: tick,
                    Roots: [new RenderGraphRoot(Height: 1.0, Instance: "pattern", Width: 1.0)],
                    Tick: tick
                );

                _ = runtime.ProduceFrame(
                    context: default,
                    frame: in frame
                );

                return (runtime.Node(instance: 0).FrameCounter > 0UL);
            }
        );

        var regionBuffers = gpu.CreatedObjects.Where(predicate: created => (created.Bytes == ((ulong)byteCount))).ToArray();

        Assert.Equal(expected: ((int)RenderGraphRuntime.DefaultInFlightFrames), actual: regionBuffers.Length);
        Assert.All(collection: regionBuffers, action: created => Assert.NotEqual(expected: frames, actual: created.ThreadId));
        Assert.Equal(
            actual: runtime.Node(instance: 0).RegionBytes,
            expected: GpuRegion.BytesOf(
                byteCount: byteCount,
                policy: GpuResidencyPolicy.Ring,
                slotCount: ((int)RenderGraphRuntime.DefaultInFlightFrames)
            )
        );
    }
    /// <summary>The node records a staged region's copy after the frame's passes, whose recorders write the regions, but
    /// submits it ahead of them, so every buffer state one command buffer leaves must be the state the next one declares:
    /// replayed in submission order as Direct3D 12 tracks a submission's buffer states, no transition of the frames that
    /// copy the source's region starts from another state than the one the command buffers before it left.</summary>
    [Fact]
    public void AStagedRegionsCopyAndItsReadersAgreeOnItsStateInSubmissionOrder() {
        var gpu = new UploadModelGpu();
        var recorders = new Recorders();
        var upload = new FakeUpload(format: ImagePixelFormat.B8G8R8A8Unorm);

        SourceConversionPackage.RegisterAll(packages: recorders.Registry);
        recorders.Registry.RegisterSource(
            factory: _ => upload,
            package: Upload
        );

        using var runtime = Runtime(gpu, recorders, Set(RenderGraphInstance.Source(name: "pattern", producer: "test")), "pattern", new RenderGraphRuntimeGraph[1]);

        var index = 0L;

        // A new tick each frame converts, and the region the upload rewrote owes a copy.
        TestLiveness.Until(
            reason: () => "The staged source never copied three times.",
            step: () => {
                index++;

                var frame = new RenderGraphFrame(
                    DisplayHeight: Display,
                    DisplayHertz: 60,
                    DisplayWidth: Display,
                    Footprints: [],
                    Index: index,
                    Roots: [new RenderGraphRoot(Height: 1.0, Instance: "pattern", Width: 1.0)],
                    Tick: index
                );

                _ = runtime.ProduceFrame(
                    context: default,
                    frame: in frame
                );

                return (gpu.UploadCopies >= 3);
            }
        );
    }
    /// <summary>A converter the runtime makes for CPU pixels a producer holds outside the set (a camera's or a capture's CPU
    /// tier, a capture fill) runs the conversion its descriptor names on a node of its own: once its graph installs, each
    /// conversion leaves the device-local buffer the conversion reads holding exactly the header and the pixels, under the
    /// model that runs the copy kernel, and hands out the conversion's image. A descriptor no conversion reads is refused
    /// by name and converts nothing.</summary>
    [Fact]
    public void AConverterConvertsPixelsOutsideTheSetThroughItsDescriptorsConversion() {
        const uint Extent = 8;
        var gpu = new UploadModelGpu();
        var recorders = new Recorders();

        SourceConversionPackage.RegisterAll(packages: recorders.Registry);
        recorders.Registry.RegisterSource(
            factory: _ => new FakeUpload(format: ImagePixelFormat.B8G8R8A8Unorm),
            package: Upload
        );

        using var runtime = Runtime(gpu, recorders, Set(RenderGraphInstance.Source(name: "pattern", producer: "test")), "pattern", new RenderGraphRuntimeGraph[1]);

        var descriptor = new ImageSourceDescriptor(
            Cadence: ImageSourceCadence.Tick,
            Color: ImageColorEncoding.Srgb,
            Content: ImageContentClass.External,
            Format: ImagePixelFormat.B8G8R8A8Unorm,
            Height: Extent,
            Producer: "camera",
            Transport: ImageSourceTransport.Imported,
            Width: Extent
        );
        var header = ImageSourceUploadLayout.HeaderOf(
            color: descriptor.Color,
            format: descriptor.Format,
            height: Extent,
            width: Extent
        );
        var byteCount = ImageSourceUploadLayout.ByteCount(header: in header);
        var pixels = new byte[((Extent * Extent) * 4U)];
        var expected = new byte[byteCount];

        for (var index = 0; (index < pixels.Length); index++) {
            pixels[index] = ((byte)((index * 7) + 3));
        }

        ImageSourceUploadLayout.Write(
            header: in header,
            region: expected
        );
        pixels.CopyTo(array: expected, index: ImageSourceUploadLayout.HeaderBytes);

        using var converter = runtime.CreateConverter(
            descriptor: descriptor,
            name: "camera:Color"
        );

        Assert.Null(@object: converter.Fault);
        Assert.Equal(expected: 0, actual: converter.ImageViewHandle);
        TestLiveness.Until(
            reason: () => "The converter's conversion never built.",
            step: () => converter.TryConvert(
                context: default,
                planes: pixels
            )
        );
        Assert.NotEqual(expected: 0, actual: converter.ImageViewHandle);
        Assert.Equal(
            actual: gpu.DeviceLocal(sizeBytes: ((ulong)byteCount)),
            expected: expected
        );

        using var refused = runtime.CreateConverter(
            descriptor: (descriptor with { Format = ((ImagePixelFormat)0) }),
            name: "refused"
        );

        Assert.Contains(
            actualString: refused.Fault,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "which no conversion reads"
        );
        Assert.False(condition: refused.TryConvert(
            context: default,
            planes: pixels
        ));
    }
    /// <summary>A converter of an imported image (a desktop capture of an HDR display, copied into shared targets on the
    /// GPU) converts it on the device, never reading it back: each conversion binds the image to the scRGB conversion's
    /// input, moves it from the layout its producer leaves it in to a sampled read and back, dispatches the conversion
    /// over its extent writing its output, and holds the producer's lease until that submission retires; the output is
    /// what the converter hands out. An image of another extent is refused and its lease retired at once, a descriptor no
    /// image conversion reads is refused by name, and a converter of CPU pixels takes no image.</summary>
    [Fact]
    public void AnImageConverterConvertsAnImportedImageOnTheDeviceUnderItsLease() {
        const uint Extent = 8;
        var gpu = new FakePipelineGpu {
            Recording = true,
        };
        var recorders = new Recorders();

        SourceConversionPackage.RegisterAll(packages: recorders.Registry);
        recorders.Registry.RegisterSource(
            factory: _ => new FakeUpload(format: ImagePixelFormat.B8G8R8A8Unorm),
            package: Upload
        );

        using var runtime = Runtime(gpu, recorders, Set(RenderGraphInstance.Source(name: "pattern", producer: "test")), "pattern", new RenderGraphRuntimeGraph[1]);

        var descriptor = new ImageSourceDescriptor(
            Cadence: ImageSourceCadence.Tick,
            Color: ImageColorEncoding.Of(colorSpace: DisplayColorSpace.ScRgb),
            Content: ImageContentClass.External,
            Format: ImagePixelFormat.R16G16B16A16Float,
            Height: Extent,
            Producer: "capture",
            Transport: ImageSourceTransport.Imported,
            Width: Extent
        );
        const nint ImageHandle = 0x7100;
        const nint ImageView = 0x7101;
        var image = new ShaderPipelineExternalImage(
            Format: GpuPixelFormat.R16G16B16A16Float,
            Height: Extent,
            ImageHandle: ImageHandle,
            ImageViewHandle: ImageView,
            Label: Puck.Abstractions.Presentation.DeliveryLabel.ForSource(external: true, source: Puck.Abstractions.Presentation.DeliveryPublicSource.DeviceOrCapture),
            Layout: GpuImageLayout.External,
            Width: Extent
        );
        var acquired = 0;
        var released = 0;

        GpuImageLease Acquire() {
            acquired++;

            return new GpuImageLease(
                ImageViewHandle: ImageView,
                Release: _ => released++
            );
        }

        var converter = runtime.CreateImageConverter(
            descriptor: descriptor,
            name: "capture:monitor 0"
        );

        Assert.Null(@object: converter.Fault);
        Assert.Equal(expected: ImagePixelFormat.R16G16B16A16Float, actual: converter.Format);
        TestLiveness.Until(
            reason: () => "The image converter's conversion never built.",
            step: () => converter.TryConvert(
                context: default,
                image: image,
                lease: Acquire()
            )
        );
        Assert.NotEqual(expected: 0, actual: converter.ImageViewHandle);
        Assert.Equal(expected: FrameCompletion.Rendered, actual: converter.Render.Completion);
        // The conversion read the imported image at its input binding and dispatched once over its 8x8 extent.
        Assert.Contains(
            collection: gpu.DescriptorWrites,
            filter: write => (write.Handle == ImageView)
        );
        Assert.Equal(expected: (1U, 1U, 1U), actual: gpu.Dispatches[^1]);
        // It moved the image from its producer's layout to a sampled read, and handed it back in that layout.
        var transitions = gpu.Barriers
            .Where(predicate: barrier => (barrier.Handle == ImageHandle))
            .Select(selector: static barrier => (barrier.Barrier.OldLayout, barrier.Barrier.NewLayout))
            .ToArray();

        Assert.Contains(collection: transitions, expected: (GpuImageLayout.External, GpuImageLayout.ShaderReadOnly));
        Assert.Equal(expected: GpuImageLayout.External, actual: transitions[^1].NewLayout);
        // Every lease the converter was handed is held by a submission or retired; disposing the converter retires the rest.
        Assert.True(condition: (released <= acquired));
        converter.Dispose();
        Assert.Equal(actual: released, expected: acquired);

        // An image of another extent is refused, its lease retired at once.
        using var other = runtime.CreateImageConverter(
            descriptor: descriptor,
            name: "capture:monitor 1"
        );

        Assert.False(condition: other.TryConvert(
            context: default,
            image: new ShaderPipelineExternalImage(
                Format: GpuPixelFormat.R16G16B16A16Float,
                Height: Extent,
                ImageHandle: ImageHandle,
                ImageViewHandle: ImageView,
                Label: Puck.Abstractions.Presentation.DeliveryLabel.ForSource(external: true, source: Puck.Abstractions.Presentation.DeliveryPublicSource.DeviceOrCapture),
                Layout: GpuImageLayout.External,
                Width: (Extent * 2U)
            ),
            lease: Acquire()
        ));
        Assert.Equal(actual: released, expected: acquired);
        Assert.Equal(expected: FrameCompletion.Refused, actual: other.Render.Completion);
        Assert.Throws<InvalidOperationException>(testCode: () => other.TryConvert(
            context: default,
            planes: new byte[((Extent * Extent) * 8U)]
        ));

        // No image conversion reads an 8-bit sRGB import; the descriptor is refused by name and converts nothing.
        using var refused = runtime.CreateImageConverter(
            descriptor: (descriptor with {
                Color = ImageColorEncoding.Srgb,
                Format = ImagePixelFormat.B8G8R8A8Unorm,
            }),
            name: "refused"
        );

        Assert.Contains(
            actualString: refused.Fault,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "which no conversion reads on the device"
        );
        Assert.False(condition: refused.TryConvert(
            context: default,
            image: image,
            lease: Acquire()
        ));
        Assert.Equal(actual: released, expected: acquired);

        // A converter of CPU pixels takes no imported image, and retires its lease.
        using var pixels = runtime.CreateConverter(
            descriptor: (descriptor with { Transport = ImageSourceTransport.Imported }),
            name: "pixels"
        );

        Assert.False(condition: pixels.TryConvert(
            context: default,
            image: image,
            lease: Acquire()
        ));
        Assert.Equal(actual: released, expected: acquired);
    }
    [Fact]
    public void ARefusedUploadRendersNothingAndNamesItsFault() {
        var gpu = new FakePipelineGpu();
        var recorders = new Recorders();
        var upload = new FakeUpload(format: ImagePixelFormat.B8G8R8A8Unorm) {
            Refusal = "the test producer refused its settings",
        };

        SourceConversionPackage.RegisterAll(packages: recorders.Registry);
        recorders.Registry.RegisterSource(
            factory: _ => upload,
            package: Upload
        );

        var set = Set(
            RenderGraphInstance.Source(
                name: "pattern",
                producer: "test"
            ),
            Instance(
                name: "left",
                reads: new RenderGraphRead(Producer: "pattern")
            ),
            Instance(
                name: "right",
                reads: new RenderGraphRead(Producer: "pattern")
            )
        );

        using var runtime = Runtime(
            gpu,
            recorders,
            set,
            "left",
            null!,
            Graph(ScreensGraph(false, "screen"), ("screen", "pattern")),
            Graph(ScreensGraph(false, "screen"), ("screen", "pattern"))
        );

        for (var index = 0; (index < 4); index++) {
            Produce(
                index: index,
                runtime: runtime,
                tick: index
            );
        }

        Assert.Equal(expected: 0L, actual: upload.Writes);
        Assert.Equal(expected: 0UL, actual: runtime.Node(instance: 0).FrameCounter);
        Assert.Equal(
            actual: runtime.UnservedCaptureReasonOf(instance: "pattern"),
            expected: "the instance 'pattern' has produced no output: the test producer refused its settings"
        );
        TestLiveness.Until(step: () => {
            Produce(index: (runtime.Latest!.Frame + 1), runtime: runtime, tick: 1);

            return (runtime.Node(instance: 1).FrameCounter > 0UL);
        });
        Assert.Equal(expected: FrameCompletion.Refused, actual: runtime.Render.Completion);
        Assert.Contains(expectedSubstring: upload.Refusal!, actualString: runtime.Render.Reason);
    }
    // The law: a source whose producer is not running is a defined outcome its readers draw as their stand-in, so it
    // holds no reader's frame incomplete, where a refused upload (the test above) refuses every reader.
    [Fact]
    public void AnAbsentUploadHoldsNoReaderIncomplete() {
        var gpu = new FakePipelineGpu();
        var recorders = new Recorders();
        var upload = new FakeUpload(format: ImagePixelFormat.B8G8R8A8Unorm) {
            Absent = true,
            Refusal = "the test producer is not running",
        };

        SourceConversionPackage.RegisterAll(packages: recorders.Registry);
        recorders.Registry.RegisterSource(
            factory: _ => upload,
            package: Upload
        );

        var set = Set(
            RenderGraphInstance.Source(
                name: "pattern",
                producer: "test"
            ),
            Instance(
                name: "left",
                reads: new RenderGraphRead(Producer: "pattern")
            ),
            Instance(
                name: "right",
                reads: new RenderGraphRead(Producer: "pattern")
            )
        );

        using var runtime = Runtime(
            gpu,
            recorders,
            set,
            "left",
            null!,
            Graph(ScreensGraph(false, "screen"), ("screen", "pattern")),
            Graph(ScreensGraph(false, "screen"), ("screen", "pattern"))
        );

        for (var index = 0; (index < 4); index++) {
            Produce(
                index: index,
                runtime: runtime,
                tick: index
            );
        }

        TestLiveness.Until(step: () => {
            Produce(index: (runtime.Latest!.Frame + 1), runtime: runtime, tick: 1);

            return (runtime.Node(instance: 1).FrameCounter > 0UL);
        });
        Assert.Equal(expected: 0L, actual: upload.Writes);
        Assert.Equal(expected: FrameCompletion.Rendered, actual: runtime.Render.Completion);
    }

    // An upload of a SourceExtent-square image that counts what it writes.
    private sealed class FakeUpload(ImagePixelFormat format) : IRenderGraphSourceUpload {
        public ImageSourceDescriptor? Descriptor => ((Refusal is null)
            ? new ImageSourceDescriptor(
                Cadence: ImageSourceCadence.Tick,
                Color: ImageColorEncoding.Srgb,
                Content: ImageContentClass.Deterministic,
                Format: format,
                Height: SourceExtent,
                Producer: "test",
                Transport: ImageSourceTransport.Uploaded,
                Width: SourceExtent
            )
            : null);
        public string? Fault => Refusal;
        public bool Absent { get; init; }
        public bool IsAbsent => (Absent && (Refusal is not null));
        public string? Refusal { get; init; }
        public long Writes { get; private set; }

        public void Dispose() { }
        public FrameRender Write(long tick, GpuRegion region) {
            Writes++;

            Span<byte> word = stackalloc byte[4];

            BitConverter.TryWriteBytes(destination: word, value: ((uint)tick));

            _ = region.Write(
                bytes: word,
                offset: ImageSourceUploadLayout.HeaderBytes
            );

            return FrameRender.Rendered;
        }
    }
}
