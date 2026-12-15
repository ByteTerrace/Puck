namespace Puck.Shaders;

public static partial class SdfWorldPackage {
    /// <summary>The fitted infinity records in one consumer's pass block: one per sky-layer slot, matching
    /// <c>Puck.SignedDistance.SdfSky.MaxLayers</c>.</summary>
    public const int SkyViewCount = 8;
    /// <summary>The float4 rows of one fitted record, matching the 80-byte <c>SdfSkyView</c> parameter record.</summary>
    public const int SkyViewRows = 5;
    /// <summary>The bytes the fitted records add to each sky pass block: forty float4 values.</summary>
    public const int SkyViewBytes = ((SkyViewCount * SkyViewRows) * 16);
    /// <summary>The fitted infinity records for the consumer this pass renders (<c>float4[40]</c>).</summary>
    public const string SkyViews = "skyViews";
    /// <summary>The active sky field grid, independent of the lit view's render grid and composite output.</summary>
    public const string SkyFieldExtent = "skyFieldExtent";
    /// <summary>The infinity images read under this consumer's existing graph-read leases, one per sky-layer slot.</summary>
    public const string SkyViewImages = "skyViewImages";
    /// <summary>The pass-block value the sky and composite passes read, one when the lit image and the surface transport
    /// the composite reads are the resolve's at the output extent (<see cref="Fragment"/>, <see cref="TemporalFragment"/>),
    /// zero when they are views' at the render extent with the visibility records: the sky's in every fragment, and a
    /// <see cref="NativeFragment"/> composite's (<c>uint</c>).</summary>
    public const string ResolvedSurface = "resolvedSurface";
    /// <summary>Whether the resolved view binds the glass overlay and its output-tile decisions.</summary>
    public const string HasGlassOverlay = "hasGlassOverlay";
    /// <summary>The resolve's output-tile decisions, including the overlay selection.</summary>
    public const string ResolvedTilesRead = "resolvedTiles";
    /// <summary>The pass-block value the composite weights its image meter toward the image's centre by, in [0, 1]
    /// (<c>Puck.SignedDistance.SdfExposure.Center</c>; <c>float</c>).</summary>
    public const string ExposureCenter = "exposureCenter";
    /// <summary>The composite's image meter: <c>Puck.SignedDistance.SdfExposure.MeterBins</c> words, each the weight of
    /// the output pixels whose exposed luminance falls in its log bin, which the composite adds to and its recorder reads
    /// back (<c>uint</c>).</summary>
    public const string ExposureMeterWritten = "exposureMeterRW";
    /// <summary>Whether the frame submits bounded media for the composite.</summary>
    public const string HasVolumes = "hasVolumes";
    /// <summary>The composite's output-tile flags and candidate medium masks.</summary>
    public const string CompositeTilesRead = "compositeTiles";
    /// <summary>The tile classifier's output flags and masks.</summary>
    public const string CompositeTilesWritten = "compositeTilesRW";
    /// <summary>The count of deferred tiles followed by their output tile indices.</summary>
    public const string CompositeListRead = "compositeList";
    /// <summary>The list the tile classifier appends to.</summary>
    public const string CompositeListWritten = "compositeListRW";
    /// <summary>The three indirect dispatch argument words the classifier writes.</summary>
    public const string CompositeArgumentsWritten = "compositeArgumentsRW";
    /// <summary>The particles' light over the output extent, a texel spanning <see cref="ParticleLightTexel"/> output pixels
    /// a side, <see cref="ParticleLightTexelWords"/> words a texel (fixed point, <c>SDF_PARTICLE_LIGHT_SCALE</c> a nit),
    /// which the particle pass adds every visible particle into and the composite adds to its pixel before the exposure
    /// (<c>uint</c>). The composite's recorder owns it and clears it before the particle pass; a buffer shorter than the
    /// grid (the tables' dummy, bound while no particle flies) holds none.</summary>
    public const string ParticleLightWritten = "particleLightRW";
    /// <summary>The output pixels a texel of the particles' light spans along each axis, one or two: the view's quality
    /// (<c>uint</c>).</summary>
    public const string ParticleLightTexel = "particleLightTexel";
    /// <summary>The fixed-point steps a nit of the particles' light (<see cref="ParticleLightWritten"/>) holds: a word
    /// reaches about sixteen million nits, and a particle adds no less than a step's share.</summary>
    public const float ParticleLightScale = 256f;
    /// <summary>The words a texel of the particles' light holds: red, green and blue of the light seen directly, then of
    /// the light behind the glass the pixel shows, which the composite reads through that glass.</summary>
    public const int ParticleLightTexelWords = 6;
    /// <summary>The particle emitters whose drift one pass block carries, matching
    /// <c>Puck.SignedDistance.SdfParticles.MaxEmitters</c>.</summary>
    public const int ParticleEmitterCount = 8;
    /// <summary>The frame's particle emitters' drift, two <c>float4</c> an emitter in the order of the frame's sampled
    /// table: how far its particles have drifted across its cell along each axis, as the share of a crossing in
    /// <c>[0, 1)</c>, then the whole crossings before it modulo
    /// <c>Puck.SdfVm.SdfFrameSampled.EmitterWrapPeriod</c>, whole numbers a float holds exactly. The composite's
    /// recorder writes it each recording, so the particles move while the sampled table stands
    /// (<c>float4[16]</c>).</summary>
    public const string ParticleDrift = "particleDrift";
    /// <summary>The lit image the sky and composite passes read: views' color at the render extent for the sky, and the
    /// lit image at the output extent for the composite.</summary>
    public const string LitImage = "lit";
    /// <summary>The surface transport the composite reads in a reduced or temporal view (<see cref="Parts.Transport"/>).</summary>
    public const string TransportRead = "transport";
    /// <summary>The surface transport the resolve writes.</summary>
    public const string TransportWritten = "transportRW";
    /// <summary>The sky's lowest field run, read by the composite.</summary>
    public const string SkyBaseImage = "skyBase";
    /// <summary>The sky's lowest field run, written by the sky.</summary>
    public const string SkyBaseWritten = "skyBaseRW";

    /// <summary>Gets the sky's upper field runs' images, six half floats a run, as the composite reads them, in order. A
    /// property, so a declaration in any partial file reads it whatever order they initialize in.</summary>
    public static IReadOnlyList<string> SkyUpperImages => SkyBindings.Images;
    /// <summary>Gets the sky's upper field runs' images as the sky writes them, in order.</summary>
    public static IReadOnlyList<string> SkyUpperWritten => SkyBindings.Written;

    // NativeFragment reads these during type initialization in a different partial file.
    private static class SkyBindings {
        internal static readonly IReadOnlyList<string> Images = ["skyUpper0", "skyUpper1", "skyUpper2"];
        internal static readonly IReadOnlyList<string> Written = ["skyUpper0RW", "skyUpper1RW", "skyUpper2RW"];
    }
    /// <summary>The sky and composite interface: the common frame values and <see cref="ResolvedSurface"/>, the lit image,
    /// the visibility records a native view's lit image is read through, the surface transport a
    /// reduced view's is, the sky's field runs as the sky writes them and as the composite reads them, the screens a
    /// panorama layer or a textured disc samples, the output, the composite's image meter and its centre weight, the field
    /// view's colours the composite lays over the view, the work counters, and the World group's tables. Each pass
    /// binds a filler at every member it does not read or write.</summary>
    public static IReadOnlyList<ShaderInterfaceMember> SkyMembers => SkyDeclaration.Members;

    /// <summary>Adds the output-tile survey and the bounded indirect list to the installed composite.</summary>
    public static RenderGraphPackageFragment WithCompositeTiles(RenderGraphPackageFragment fragment) {
        var passes = new List<RenderGraphFragmentPass>(capacity: (fragment.Passes.Count + 1));
        foreach (var pass in fragment.Passes) {
            if (pass.Name != Parts.Composite) {
                passes.Add(item: pass);
                continue;
            }
            var inputs = pass.Inputs.Where(predicate: static input => !SkyRuns.Contains(input.Name) && (input.Name != Parts.FieldColors)).ToArray();

            passes.Add(item: Pass(name: Parts.CompositeSurvey, outputs: [Parts.CompositeTiles, Parts.CompositeList, Parts.CompositeArguments]) with {
                Inputs = inputs,
                InputAccesses = [.. inputs.Select(selector: static _ => RenderGraphPortAccess.ComputeRead)],
                Members = SkyMembers,
            });
            passes.Add(item: pass with {
                Dispatch = ShaderPipelineDispatch.Indirect(arguments: Parts.CompositeArguments),
                Inputs = [.. pass.Inputs, new ResourceReference(Name: Parts.CompositeTiles), new ResourceReference(Name: Parts.CompositeList)],
                InputAccesses = [.. pass.InputAccesses, RenderGraphPortAccess.ComputeRead, RenderGraphPortAccess.ComputeRead],
            });
        }
        return fragment with {
            Passes = passes,
            Resources = [
                .. fragment.Resources,
                Buffer(count: [Term(1, ShaderPipelineCountBasis.ExtentTiles)], name: Parts.CompositeTiles, sizeBytes: null, strideBytes: (4 * sizeof(uint))),
                Buffer(count: [Term(1, ShaderPipelineCountBasis.ExtentTiles), Term(1, ShaderPipelineCountBasis.Viewports)], name: Parts.CompositeList, sizeBytes: null, strideBytes: sizeof(uint)),
                Buffer(count: null, name: Parts.CompositeArguments, sizeBytes: ShaderPipelineDispatch.ArgumentBytes, strideBytes: sizeof(uint)),
            ],
        };
    }

    public static partial class Parts {
        /// <summary>The output tile classifier before composition.</summary>
        public const string CompositeSurvey = "composite-survey";
        /// <summary>One row of flags and medium candidates per output tile.</summary>
        public const string CompositeTiles = "compositeTiles";
        /// <summary>One entry per deferred tile and the count of entries.</summary>
        public const string CompositeList = "compositeList";
        /// <summary>The dispatch arguments for the full composition of deferred tiles.</summary>
        public const string CompositeArguments = "compositeArguments";
    }

    // The sky's field-run images, in the order the sky writes them: the base run, then the upper runs' packed images. A
    // property, so the fragments that name them read them whatever order the partial files initialize in.
    private static string[] SkyRuns => [Parts.SkyBase, Parts.SkyUpper0, Parts.SkyUpper1, Parts.SkyUpper2];
    // The images the sky's field runs are held in, at the render extent (the output extent in a native view): half
    // floats, one allocation every frame slot shares, since the composite reads them in the frame the sky writes them.
    // Each texel's base alpha says whether the sky evaluated it.
    private static ShaderPipelineResource[] SkyResources => [
        .. SkyRuns.Select(selector: static run => Image(format: RenderGraphPackageCatalog.WorkingFormat, from: null, name: run, retained: true)),
    ];

    private static class SkyDeclaration {
        internal static readonly IReadOnlyList<ShaderInterfaceMember> Members = [
            .. Values,
            Value(name: ResolvedSurface, type: ShaderValueType.Uint),
            Value(name: HasGlassOverlay, type: ShaderValueType.Uint),
            Value(name: SkyFieldExtent, type: ShaderValueType.Uint2),
            Value(name: ExposureCenter, type: ShaderValueType.Float),
            Value(name: ParticleLightTexel, type: ShaderValueType.Uint),
            Value(name: HasVolumes, type: ShaderValueType.Uint),
            ShaderInterfaceMember.Value(group: ShaderInterfaceGroup.Pass, length: (SkyViewCount * SkyViewRows), name: SkyViews, type: ShaderValueType.Float4),
            ShaderInterfaceMember.Value(group: ShaderInterfaceGroup.Pass, length: (ParticleEmitterCount * 2), name: ParticleDrift, type: ShaderValueType.Float4),
            ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, length: SkyViewCount, name: SkyViewImages, type: ShaderValueType.Float4),
            ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: LitImage, type: ShaderValueType.Float4),
            ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: Parts.GlassOverlay, type: ShaderValueType.Float4),
            Read(element: ShaderValueType.Uint, name: ResolvedTilesRead),
            Read(element: ShaderValueType.Uint, name: VisibilityRecords),
            Read(element: ShaderValueType.Uint2, name: TransportRead),
            Written(element: ShaderValueType.Uint, name: ExposureMeterWritten),
            Written(element: ShaderValueType.Uint, name: ParticleLightWritten),
            Read(element: ShaderValueType.Uint4, name: CompositeTilesRead),
            Written(element: ShaderValueType.Uint4, name: CompositeTilesWritten),
            Read(element: ShaderValueType.Uint, name: CompositeListRead),
            Written(element: ShaderValueType.Uint, name: CompositeListWritten),
            Written(element: ShaderValueType.Uint, name: CompositeArgumentsWritten),
            Read(element: ShaderValueType.Uint, name: FieldColors),
            // The glass image and the glass tiles (GlassTiles): every view's sky and a native view's composite read the
            // glass image where the tiles show a pixel's tile, and the composite tints the sky behind glass by the image's
            // sky filter; a view with no glass this frame binds the tables' dummy at both, which holds no tile.
            Read(element: ShaderValueType.Uint, name: GlassImage),
            Read(element: ShaderValueType.Uint, name: GlassTiles),
            ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: SkyBaseImage, type: ShaderValueType.Float4),
            .. SkyUpperImages.Select(selector: static name => ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: name, type: ShaderValueType.Float4)),
            ShaderInterfaceMember.StorageImage(format: RenderGraphPackageCatalog.WorkingFormat, group: ShaderInterfaceGroup.Pass, name: SkyBaseWritten, type: ShaderValueType.Float4),
            .. SkyUpperWritten.Select(selector: static name => ShaderInterfaceMember.StorageImage(format: RenderGraphPackageCatalog.WorkingFormat, group: ShaderInterfaceGroup.Pass, name: name, type: ShaderValueType.Float4)),
            ShaderInterfaceMember.StorageImage(format: RenderGraphPackageCatalog.WorkingFormat, group: ShaderInterfaceGroup.Pass, name: Output, type: ShaderValueType.Float4),
            ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, length: ScreenSourceCount, name: ScreenSources, type: ShaderValueType.Float4),
            // The world's shelter, which a landing particle falls in and a falling one is hidden by.
            MeshShadowCoverMember,
            ShaderWorkCounters.BufferMember,
            .. Tables,
        ];
    }
}
