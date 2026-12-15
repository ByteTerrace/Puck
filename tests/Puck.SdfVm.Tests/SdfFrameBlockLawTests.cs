using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Presentation;
using Puck.Maths;
using Puck.Shaders;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>Holds <see cref="SdfFrameBlock"/> to the pass block the kernels read: every value the <c>sdf.world</c> package
/// declares is written, at the offset its generated declaration reads, and the mesh pass's interface lays the same block
/// out member for member, so it binds the block its node writes.</summary>
public sealed class SdfFrameBlockLawTests {
    [Theory]
    [InlineData("clock", true, false, false)]
    [InlineData("lanes.world2", false, true, false)]
    [InlineData("edge.crease", false, false, true)]
    [InlineData("material.roughness", false, false, false)]
    public void DefaultProgramReadsDriveClockLanesAndTheEdgeSearchAndCarryIdentity(string input, bool clock, bool lanes, bool edges) {
        var shade = SdfShadeProgram.Compile(new("default", [], [new(SdfShadePhase.Surface, "roughness", new("input", Name: input))]));
        var frame = Frame() with { ShadePrograms = true, ShadeDefault = shade, Clock = new(600, 0), WorldLanes = new(1, 2, 3, 4) };
        var block = new byte[SdfFrameBlock.SizeBytes];
        SdfFrameBlock.Write(block: block, frame: frame, view: 0, width: 8, height: 8, tables: new(0, 0, 0, 0, ShadeDefaultFirst: 123));
        int Offset(string member) => (int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member);
        Assert.Equal(clock, BitConverter.ToSingle(block, Offset(SdfWorldPackage.FlowClock)) != 0);
        Assert.Equal(lanes ? 3f : 0f, BitConverter.ToSingle(block, Offset(SdfWorldPackage.WorldLanes) + 8));
        Assert.Equal(edges ? 1u : 0u, BitConverter.ToUInt32(block, Offset(SdfWorldPackage.InkEdges)));
        Assert.Equal(123u, BitConverter.ToUInt32(block, Offset(SdfWorldPackage.ShadeDefault)));
        Assert.Equal(shade.IdentityBytes.ToArray(), block.AsSpan(Offset(SdfWorldPackage.ShadeIdentity), shade.IdentityBytes.Length).ToArray());
    }
    [Fact]
    public void StampFadeBelongsToOneViewAndOtherViewsStaySolid() {
        var frame = Frame();
        var seat = frame.Views[0] with { StampFade = new SdfStampFade(FirstSlot: 41, Opacity: 0.375f, SlotCount: 368) };
        var mirror = new SdfViewSnapshot(Camera: seat.Camera, Region: seat.Region);

        frame = frame with { Views = [seat, mirror] };
        var block = new byte[SdfFrameBlock.SizeBytes];
        var offset = checked((int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: SdfWorldPackage.StampFade));

        SdfFrameBlock.Write(block: block, frame: frame, height: 1, tables: default, view: 0, width: 1);
        Assert.Equal(41f, BitConverter.ToSingle(startIndex: offset, value: block));
        Assert.Equal(368f, BitConverter.ToSingle(startIndex: (offset + 4), value: block));
        Assert.Equal(0.375f, BitConverter.ToSingle(startIndex: (offset + 8), value: block));
        Assert.True(seat.StampFade.IsPartial);
        Assert.False(mirror.StampFade.IsPartial);

        // First person rejects the whole stamp in selection. Its range and zero opacity must
        // reach the shader even though the remaining geometry can use early depth.
        var hidden = seat.StampFade with { Opacity = 0f };
        Assert.False(hidden.IsPartial);
        Assert.False((hidden with { Opacity = 1f }).IsPartial);
        frame = frame with { Views = [seat with { StampFade = hidden }, mirror] };
        SdfFrameBlock.Write(block: block, frame: frame, height: 1, tables: default, view: 0, width: 1);
        Assert.Equal(41f, BitConverter.ToSingle(startIndex: offset, value: block));
        Assert.Equal(368f, BitConverter.ToSingle(startIndex: (offset + 4), value: block));
        Assert.Equal(0f, BitConverter.ToSingle(startIndex: (offset + 8), value: block));
        SdfFrameBlock.Write(block: block, frame: frame, height: 1, tables: default, view: 1, width: 1);
        Assert.Equal(0f, BitConverter.ToSingle(startIndex: (offset + 4), value: block));
    }
    [Fact]
    public void IndirectSourceBitsReachThePassBlock() {
        var block = new byte[SdfFrameBlock.SizeBytes];
        var offset = checked((int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: SdfWorldPackage.IndirectSources));

        SdfFrameBlock.Write(block: block, frame: Frame(), height: 1, tables: default, view: 0, width: 1);
        // Every source category is captured and enabled by default, including screen emission.
        Assert.Equal(31u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(source: block.AsSpan(start: offset)));
        var frame = Frame() with { IndirectSources = SdfIndirectSources.Sky | SdfIndirectSources.Screens };

        SdfFrameBlock.Write(block: block, frame: frame, height: 1, tables: default, view: 0, width: 1);
        Assert.Equal(24u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(source: block.AsSpan(start: offset)));
    }

    // The values the writer leaves as their zero default on every frame: the extent, which the node writes, the view
    // base, since each instance renders its one view at row zero, and the mesh path's values, which the pass recorder
    // writes per pass after it.
    // The preceding view and its flow lanes are written together by WritePreviousView, which this fixture does not call.
    private static readonly string[] ZeroValues = [ShaderFrameInterface.Extent, SdfWorldPackage.ViewBase, SdfWorldPackage.PreviousView, SdfWorldPackage.PreviousFlowLanes,
        // This fixture reads neither clock, lanes nor edges; the targeted read-flag law covers their nonzero cases.
        SdfWorldPackage.FlowClock, SdfWorldPackage.WorldLanes, SdfWorldPackage.InkEdges,
        SdfWorldPackage.ShadePrograms, SdfWorldPackage.ShadeDefault, SdfWorldPackage.ShadeView, SdfWorldPackage.ShadeIdentity, SdfWorldPackage.ShadeDemand,
        // The view binds no programs of its own, so its gloss reads its materials' rows (row 23) and names no table.
        SdfWorldPackage.ShadeGloss,
        // The fixture's view carries no clip, and keeps no trail, which the recorder's temporal values carry.
        SdfWorldPackage.ViewClip, SdfWorldPackage.HistoryTrail,
        // The views filter and bins passes alone read the widths, and their recorder writes them from the frame's plan
        // just before each dispatches (SdfFrameBlock.WriteShadeBins).
        SdfWorldPackage.ShadeBinWidths,
        // The reflection pass's cell and the least share that traces a ray are its recorder's, which follows the pass's
        // records (SdfFrameBlock.WriteScreenReflections).
        SdfWorldPackage.ScreenReflections, SdfWorldPackage.ReflectionLeast,
        // The frame a thinned draw's turn is counted from is the recorder's, written beside the temporal values
        // (SdfFrameBlock.WriteDrawThinningFrame).
        SdfWorldPackage.DrawThinningFrame,
        // The fixture's view shares no light with another view, so its mask of shared lights and their shares are empty.
        SdfWorldPackage.ViewBlendLights, SdfWorldPackage.ViewLightShares,
        // The fixture's frame carries no tone curve, so the curve a held tile weighs its light through is all zero.
        SdfWorldPackage.ViewsRateTone, SdfWorldPackage.ViewsRateToe,
        // The screens' image windows follow the images the pass samples, which its recorder binds
        // (SdfFrameBlock.WriteScreenWindows).
        SdfWorldPackage.ScreenWindows,
        // The cascade set is the recorder's, written after the view's values (SdfFrameBlock.WriteMeshShadows).
        SdfWorldPackage.MeshShadowCascades, SdfWorldPackage.MeshShadowCount, SdfWorldPackage.MeshShadowParameters, SdfWorldPackage.MeshShadowTexels,
        SdfWorldPackage.MeshShadowSlopes, SdfWorldPackage.MeshShadowRoles, SdfWorldPackage.MeshShadowCoverCamera, SdfWorldPackage.MeshShadowCoverTexels,
        // The irradiance volume's levels and its geometry and window serials, written with them (SdfFrameBlock.WriteMeshIrradiance).
        SdfWorldPackage.MeshIrradianceLevels, SdfWorldPackage.MeshIrradianceSpacings, SdfWorldPackage.MeshIrradianceGeometry,
        // No exposures are staged here, so the meter has no reading, a manual exposure adapts nothing locally, and the view
        // has no camera sample of its shot, so its air lights no sky (SdfFrameBlock writes zero airLight without exposures).
        SdfWorldPackage.MeterLuminance, SdfWorldPackage.MeterLight, SdfWorldPackage.LocalAdaptation, SdfWorldPackage.SkyPeakLuminance,
        SdfWorldPackage.AirLight,
        // The fixture's view is geometry only, a sky layer's geometry, which applies none of its own exposure: its consumer's
        // sky composes it in nits and exposes it with its own layers.
        SdfWorldPackage.ExposeShare];
    // The values whose trailing components the frame writer leaves zero here: the debug options' tolerance, bodies and
    // band fill three of its four; and the views rate's interval one of its four, the rest being a recorder's to write.
    private static readonly Dictionary<string, int> UsedComponents = new(StringComparer.Ordinal) { [SdfWorldPackage.DebugOptions] = 3, [SdfWorldPackage.ViewsRate] = 1 };
    private static readonly SdfTolerance Held = new(Lag: SdfTolerance.HoldInterval, Value: 2f);
    // A camera basis none of whose components is zero.
    private static readonly Quaternion Basis = Quaternion.CreateFromYawPitchRoll(pitch: 0.4f, roll: 0.5f, yaw: 0.3f);
    // A grid none of whose components is zero.
    private static readonly GridOverlayState Grid = new(
        Flags: GridOverlayFlags.World | GridOverlayFlags.Object | GridOverlayFlags.Surface,
        LineWidth: 2f,
        ObjectFrame: new Quaternion(w: 0.9f, x: 0.1f, y: 0.2f, z: 0.3f),
        ObjectOrigin: new Vector3(x: 4f, y: 5f, z: 6f),
        ObjectPatchRadius: 2f,
        ObjectPitch: new Vector3(x: 0.5f, y: 0.25f, z: 0.75f),
        PlaneY: 1f,
        WorldFrame: new Quaternion(w: 0.8f, x: 0.2f, y: 0.4f, z: 0.4f),
        WorldOrigin: new Vector3(x: 7f, y: 8f, z: 9f),
        WorldPitch: new Vector3(x: 1f, y: 0.5f, z: 2f)
    ) {
        Cursor = new Vector4(x: 1f, y: 2f, z: 3f, w: 0.5f),
        Look = new GridOverlayLook(
            CursorColor: new Vector4(x: 0.9f, y: 0.8f, z: 0.7f, w: 0.6f),
            MajorEvery: 4f,
            MarkColor: new Vector4(x: 0.2f, y: 0.3f, z: 0.4f, w: 0.5f),
            ObjectColor: new Vector4(x: 0.6f, y: 0.5f, z: 0.4f, w: 0.3f),
            Reach: 12f,
            WorldColor: new Vector4(x: 0.1f, y: 0.2f, z: 0.3f, w: 0.4f)
        ),
        Mark = new Vector4(x: 4f, y: 5f, z: 6f, w: 0.25f),
    };
    // A quality every lever of which is off its default, and the pass-block members that carry them.
    private static readonly SdfViewQuality Restricted = new() {
        DisableAmbientOcclusion = true,
        DisableSoftShadows = true,
        GeometryOnly = true,
    };
    // A geometry-only view is a sky layer's geometry, published unexposed, so its quality also zeroes the share of its own
    // exposure the view applies (SdfFrameBlock's exposeShare): that lever writes two members, each view its own.
    private static readonly string[] GeometryOnlyMembers = [SdfWorldPackage.GeometryOnly, SdfWorldPackage.ExposeShare];
    private static readonly (string Member, SdfViewQuality Quality, uint Bits, string[] Members)[] QualityValues = [
        (SdfWorldPackage.GeometryOnly, new() { GeometryOnly = true }, 1u, GeometryOnlyMembers),
        (SdfWorldPackage.DisableAmbientOcclusion, new() { DisableAmbientOcclusion = true }, 1u, [SdfWorldPackage.DisableAmbientOcclusion]),
        (SdfWorldPackage.DisableSoftShadows, new() { DisableSoftShadows = true }, 1u, [SdfWorldPackage.DisableSoftShadows]),
    ];
    // Whether a block byte lies in one of the members a lever writes.
    private static bool InMembers(int index, string[] members) => members.Any(predicate: member => {
        var offset = ((int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: member));

        return ((index >= offset) && (index < (offset + sizeof(uint))));
    });

    private static SdfFrame Frame() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        builder.Sphere(
            radius: 1f,
            material: material
        );

        return new SdfFrame(
            Program: builder.Build(),
            ProgramChanged: true,
            Views: [
                new SdfViewSnapshot(
                    Camera: new CameraSnapshot(
                        AspectRatio: 1.5f,
                        Forward: Vector3.Transform(rotation: Basis, value: Vector3.UnitZ),
                        Position: new Vector3(x: 1f, y: 2f, z: 3f),
                        Right: Vector3.Transform(rotation: Basis, value: Vector3.UnitX),
                        TanHalfFieldOfView: 0.5f,
                        Up: Vector3.Transform(rotation: Basis, value: Vector3.UnitY)
                    ) {
                        FrustumOffset = new Vector2(x: 0.25f, y: 0.5f),
                        Near = 0.5f,
                    },
                    Region: new NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f)
                ) {
                    DemandHeight = 400f,
                    Grid = Grid,
                    Quality = Restricted,
                    ScreenFidelity = 0.75f,
                    StampFade = new SdfStampFade(FirstSlot: 41, Opacity: 0.5f, SlotCount: 368),
                    PoseOverlay = new SdfPoseOverlay(FirstSlot: 12, SlotCount: 3, OverlaySlot: 200),
                    Preview = new SdfPreview(FirstSlot: 17, Opacity: 0.5f, SlotCount: 5, Tint: new Vector3(x: 0.6f, y: 0.7f, z: 0.8f), TintShare: 0.25f),
                },
            ],
            Time: 7f
        ) {
            Settings = new SdfFrameSettings {
                AmbientObscurance = new SdfAmbientOcclusion(Radius: 0.75f, Strength: 2.5f, DistanceShare: 0.125f),
                ScreenStandby = new Vector4(x: 0.1f, y: 0.2f, z: 0.3f, w: 0.4f),
                // A tolerance that holds tiles, so every one of the hold's bounds is written.
                Tolerance = Held,
                ViewsRate = new SdfViewsRate(Detail: 0.5f, Lobe: 0.25f).Under(tolerance: Held),
            },
            FarDistance = 30f,
            IndirectTier = SdfIndirectTier.High,
            Lights = Lights(),
            Occluders = Occluders(),
            Styled = new SdfShadeStyle { Enabled = true },
        };
    }
    // A full table of occluders about the camera, each of whose reach the view meets, so every word of the view's occluder
    // mask is set.
    private static SdfOccluders Occluders() {
        var occluders = new SdfOccluders();

        for (var index = 0; (index < SdfOccluders.MaxOccluders); index++) {
            Assert.True(condition: occluders.TryAdd(occluder: new SdfOccluder { Center = new Vector3(x: 1f, y: 2f, z: 3f), Radius = 0.5f, Reach = 4f, Strength = 0.5f }));
        }

        return occluders;
    }
    // Lights whose count, shadow light and curvature gains are none of them zero, and 200 lights (past any 128-bit width)
    // so the pass block proves it carries arbitrary table and frame light counts.
    private const int LightFixtureCount = 200;

    private static SdfLights Lights() {
        var lights = SdfEnvironmentFixture.ShadowedDirectional();

        for (var index = 2; (index < LightFixtureCount); index++) {
            lights.Set(index: index, light: lights[0]);
        }
        lights.Count = LightFixtureCount;
        // The primary role is the brightest directional's and the secondary the next's (SdfLights.RoleSlot), so with a point
        // light in slot 0 neither role's slot, nor any stable slot's light, is zero.
        lights.Set(index: 1, light: (lights[0] with { Shadows = 1u, Weight = (lights[0].Weight * 2f) }));
        lights.Set(index: 3, light: (lights[0] with { Kind = SdfLightKind.Point }));
        // A rim light, which every view keeps, in each later word of the view's masks, so the ranged mask's every word
        // is set as the directional mask's is.
        for (var index = 32; (index < BitWords.MaskBits); index += 32) {
            lights.Set(index: index, light: (lights[0] with { Kind = SdfLightKind.Rim }));
        }
        lights.ShadowSlots.Configure(fadeCapacity: 1, slots: 3);
        lights.ShadowSlots.SetSlot(light: 3, slot: 0);
        lights.ShadowSlots.SetSlot(light: 1, slot: 1);
        lights.ShadowSlots.SetSlot(light: 2, slot: 2);
        lights.ShadowSlots.SetHandoffs(handoffs: [new SdfShadowHandoff(Incoming: 0, Outgoing: 1, Slot: 1, Weight: 0.5f)]);
        lights.Curvature = new SdfCurvature(
            Cavity: 0.25f,
            Ink: 0.5f,
            InkColor: new Vector3(x: 0.1f, y: 0.2f, z: 0.3f),
            InkHigh: 12f,
            InkLow: 4f,
            Rim: 0.75f
        );

        return lights;
    }

    [Fact]
    public void EveryStableSlotAndBothActiveCountsReachTheFrameBlock() {
        var frame = Frame();
        var slots = frame.Lights.ShadowSlots;

        slots.Configure(fadeCapacity: 2, slots: 4);
        int[] owners = [7, 5, 3, 1];

        for (var slot = 0; (slot < owners.Length); slot++) {
            slots.SetSlot(slot: slot, light: owners[slot]);
        }
        slots.SetHandoffs(handoffs: [new(Incoming: 0, Outgoing: 7, Slot: 0, Weight: 0.25f), new(Incoming: 2, Outgoing: 3, Slot: 2, Weight: 0.75f)]);
        var block = new byte[SdfFrameBlock.SizeBytes];

        SdfFrameBlock.Write(block: block, frame: frame, height: 16, tables: default, view: 0, width: 16);
        var parameters = SdfWorldInterfaces.WorldParameters;
        var start = ((int)parameters.BlockOffsetOf(member: SdfWorldPackage.ShadowSlots));

        Assert.Equal(expected: owners, actual: Enumerable.Range(count: 4, start: 0).Select(selector: slot => BitConverter.ToInt32(startIndex: (start + (slot * sizeof(int))), value: block)));
        Assert.Equal(expected: 4u, actual: BitConverter.ToUInt32(value: block, startIndex: ((int)parameters.BlockOffsetOf(member: SdfWorldPackage.ShadowSlotCount))));
        Assert.Equal(expected: 2u, actual: BitConverter.ToUInt32(value: block, startIndex: ((int)parameters.BlockOffsetOf(member: SdfWorldPackage.ShadowFadeCount))));
    }
    [Fact]
    public void EveryDeclaredValueIsWrittenWhereItsDeclarationReadsIt() {
        var frame = Frame();
        var block = new byte[SdfFrameBlock.SizeBytes];

        SdfFrameBlock.Write(
            block: block,
            frame: frame,
            height: 200u,
            tables: new SdfPassValues(
                DebugMode: 4,
                InstanceMaskWordCount: 2u,
                MeshDraws: 5u,
                ScreenCount: 3u,
                MeshEntries: 6u
            ) {
                DebugOptions = new DebugViewOptions(Tolerance: 0.25f, Bodies: true, Band: 0.5f),
                Field = new SdfFieldValues(Plane: new Vector4(x: 1f, y: 2f, z: 3f, w: 4f), Style: new Vector4(x: 5f, y: 6f, z: 7f, w: 8f), Scope: new Vector4(x: 9f, y: 0.25f, z: 0.75f, w: 1f)),
                // The view's overlay is the frame's first, so it reads the second pose set, which starts this far in.
                PosedVertices = 9u,
            },
            view: 0,
            width: 300u
        );

        SdfFrameBlock.WriteTemporal(block: block, jitter: new Vector2(x: 0.25f, y: -0.125f), historyFrames: 3, temporal: true, moved: true);
        var parameters = SdfWorldInterfaces.WorldParameters;

        // The row names the pass, so the view's writer leaves it to the recorder.
        Assert.Equal(
            actual: BitConverter.ToUInt32(value: block, startIndex: ((int)parameters.BlockOffsetOf(member: ShaderWorkCounters.Row))),
            expected: 0u
        );
        SdfFrameBlock.WriteWorkCounterRow(
            block: block,
            row: 6u
        );
        Assert.Equal(
            actual: BitConverter.ToUInt32(value: block, startIndex: ((int)parameters.BlockOffsetOf(member: ShaderWorkCounters.Row))),
            expected: 6u
        );
        // The detail row names the pass's first named row, which the recorder alone writes, so it starts at zero.
        Assert.Equal(
            actual: BitConverter.ToUInt32(value: block, startIndex: ((int)parameters.BlockOffsetOf(member: ShaderWorkCounters.DetailRow))),
            expected: 0u
        );
        SdfFrameBlock.WriteWorkCounterDetailRow(
            block: block,
            row: 7u
        );
        Assert.Equal(
            actual: BitConverter.ToUInt32(value: block, startIndex: ((int)parameters.BlockOffsetOf(member: ShaderWorkCounters.DetailRow))),
            expected: 7u
        );
        var pass = parameters.Layout.Groups.Single(predicate: static group => (group.Group == ShaderInterfaceGroup.Pass));

        foreach (var member in pass.BlockMembers.Where(predicate: static member => !member.Name.StartsWith(comparisonType: StringComparison.Ordinal, value: "_pad"))) {
            var bytes = block.AsSpan(
                length: ((int)((member.Length == 0) ? member.Type.SizeBytes() : (member.Length * 16u))),
                start: ((int)member.Offset)
            );

            if (ZeroValues.Contains(value: member.Name)) {
                Assert.True(condition: !bytes.ContainsAnyExcept(value: ((byte)0)), userMessage: member.Name);
            } else {
                // Every component of a written value is non-zero here, so a component the writer misses reads as zero.
                var components = (UsedComponents.TryGetValue(key: member.Name, value: out var used) ? used : (int)member.Type.ComponentCount());

                for (var component = 0; (component < components); component++) {
                    Assert.True(condition: bytes.Slice(length: 4, start: (component * 4)).ContainsAnyExcept(value: ((byte)0)), userMessage: $"{member.Name}[{component}]");
                }
            }
        }

        Assert.Equal(
            actual: BitConverter.ToSingle(value: block, startIndex: ((int)parameters.BlockOffsetOf(member: SdfWorldPackage.FarDistance))),
            expected: 30f
        );
        Assert.Equal(
            actual: (BitConverter.ToUInt32(value: block, startIndex: ((int)parameters.BlockOffsetOf(member: SdfWorldPackage.LightCount))), BitConverter.ToInt32(value: block, startIndex: ((int)parameters.BlockOffsetOf(member: SdfWorldPackage.ShadowSlots)))),
            expected: (((uint)LightFixtureCount), 3)
        );
    }
    // Each shading lever, on the frame or in a view's quality, lands in its own pass-block member and nowhere else: from
    // a frame with every lever at its default, turning one lever on changes exactly that member's bytes, so no two
    // levers share or swap a member.
    [Fact]
    public void EachShadingLeverWritesItsOwnMemberAlone() {
        var authored = Frame();
        var defaults = (authored with {
            Views = [(authored.Views[0] with { Quality = default, ScreenFidelity = 0f })],
        });

        SdfFrame WithQuality(SdfViewQuality quality) => (defaults with { Views = [(defaults.Views[0] with { Quality = quality })] });

        (string[] Members, SdfFrame Frame)[] levers = [
            ([SdfWorldPackage.ScreenFidelity], (defaults with { Views = [(defaults.Views[0] with { ScreenFidelity = 1f })] })),
            (GeometryOnlyMembers, WithQuality(quality: new() { GeometryOnly = true })),
            ([SdfWorldPackage.DisableAmbientOcclusion], WithQuality(quality: new() { DisableAmbientOcclusion = true })),
            ([SdfWorldPackage.DisableSoftShadows], WithQuality(quality: new() { DisableSoftShadows = true })),
        ];

        static byte[] Block(SdfFrame frame) {
            var block = new byte[SdfFrameBlock.SizeBytes];

            SdfFrameBlock.Write(
                block: block,
                frame: frame,
                height: 200u,
                tables: new SdfPassValues(
                    DebugMode: 0,
                    InstanceMaskWordCount: 1u,
                    MeshDraws: 0u,
                    ScreenCount: 0u
                ),
                view: 0,
                width: 300u
            );

            return block;
        }

        var baseline = Block(frame: defaults);

        foreach (var (members, frame) in levers) {
            var block = Block(frame: frame);
            var changed = Enumerable.Range(count: block.Length, start: 0).Where(predicate: index => (block[index] != baseline[index])).ToArray();

            Assert.NotEmpty(collection: changed);
            Assert.All(
                action: index => Assert.True(condition: InMembers(index: index, members: members), userMessage: $"{members[0]} changed byte {index}"),
                collection: changed
            );
        }
    }
    // Quality is each view's: two views of one frame, which two instances of one residency render, write their own
    // quality into their own pass blocks and share every other value. Each lever varies independently.
    [Fact]
    public void EachViewOfOneFrameWritesItsOwnQualityAndSharesEverythingElse() {
        var authored = Frame();
        var blocks = new[] { new byte[SdfFrameBlock.SizeBytes], new byte[SdfFrameBlock.SizeBytes] };

        foreach (var (member, quality, bits, members) in QualityValues) {
            var frame = (authored with { Views = [(authored.Views[0] with { Quality = quality }), (authored.Views[0] with { Quality = default })] });

            for (var view = 0; (view < blocks.Length); view++) {
                SdfFrameBlock.Write(
                    block: blocks[view],
                    frame: frame,
                    height: 200u,
                    tables: new SdfPassValues(
                        DebugMode: 0,
                            InstanceMaskWordCount: 1u,
                        MeshDraws: 0u,
                        ScreenCount: 0u
                    ),
                    view: view,
                    width: 300u
                );
            }

            var parameters = SdfWorldInterfaces.WorldParameters;
            var offset = ((int)parameters.BlockOffsetOf(member: member));

            Assert.Equal(actual: BitConverter.ToUInt32(value: blocks[0], startIndex: offset), expected: bits);
            Assert.Equal(actual: BitConverter.ToUInt32(value: blocks[1], startIndex: offset), expected: 0u);
            for (var index = 0; (index < SdfFrameBlock.SizeBytes); index++) {
                if (!InMembers(index: index, members: members)) {
                    Assert.Equal(actual: blocks[1][index], expected: blocks[0][index]);
                }
            }
        }
    }
    // The pass block carries the camera's own near plane, so the bounded volumes start at the eye of a camera whose image
    // begins there (a cloud around the camera stays visible), and the surfaces render from that plane, never nearer than
    // the floor the mesh pass's depth needs, which the kernels read as the generated SDF_MINIMUM_NEAR.
    [Fact]
    public void ThePassBlockCarriesTheCamerasOwnNearAndTheSurfacesRenderFromTheFloorAtLeast() {
        Assert.Matches(
            actualString: SdfRenderHlsl.Generate(),
            expectedRegexPattern: $@"(?m)^#define SDF_MINIMUM_NEAR +{System.Text.RegularExpressions.Regex.Escape(str: SdfWorldPackage.MinimumNear.ToString(format: "R", provider: System.Globalization.CultureInfo.InvariantCulture))}$"
        );

        foreach (var (near, surfaces) in ((ReadOnlySpan<(float, float)>)[(0f, SdfWorldPackage.MinimumNear), (0.01f, SdfWorldPackage.MinimumNear), (8.9f, 8.9f)])) {
            var authored = Frame();
            var frame = (authored with { Views = [(authored.Views[0] with { Camera = (authored.Views[0].Camera with { Near = near }) })] });
            var block = new byte[SdfFrameBlock.SizeBytes];

            SdfFrameBlock.Write(
                block: block,
                frame: frame,
                height: 200u,
                tables: new SdfPassValues(
                    DebugMode: 0,
                    InstanceMaskWordCount: 1u,
                    MeshDraws: 0u,
                    ScreenCount: 0u
                ),
                view: 0,
                width: 300u
            );

            Assert.Equal(
                actual: BitConverter.ToSingle(value: block, startIndex: ((int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: SdfWorldPackage.NearDistance))),
                expected: near
            );
            Assert.Equal(
                actual: SdfFrameBlock.NearOf(camera: frame.Views[0].Camera),
                expected: surfaces
            );
        }
    }
    [Theory]
    [InlineData(0f, -0.0001f)]
    [InlineData(2f, -2f)]
    [InlineData(null, 0f)]
    public void FirstLandingCoversTheEyeAndClearsWhenTheFloorStands(float? distance, float encoded) {
        var block = new byte[SdfFrameBlock.SizeBytes];
        var tables = new SdfPassValues(0, 1, 0, 0) { LandingReach = distance };
        SdfFrameBlock.Write(block, tables, Frame(), 0, 300u, 200u);
        var offset = (int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(SdfWorldPackage.ViewClip);
        Assert.Equal(encoded, BitConverter.ToSingle(block, offset + 3 * sizeof(float)));
    }

    // A view's grid is its own: of two views of one frame, the one that draws a grid carries it in its block and the other
    // carries no flags, so one seat can build on a grid while another plays.
    [Fact]
    public void EachViewsBlockCarriesItsOwnGrid() {
        var authored = Frame();
        var frame = (authored with { Views = [authored.Views[0], (authored.Views[0] with { Grid = GridOverlayState.Hidden })] });
        var parameters = SdfWorldInterfaces.WorldParameters;

        byte[] Block(int view) {
            var block = new byte[SdfFrameBlock.SizeBytes];

            SdfFrameBlock.Write(
                block: block,
                frame: frame,
                height: 200u,
                tables: new SdfPassValues(
                    DebugMode: 0,
                    InstanceMaskWordCount: 1u,
                    MeshDraws: 0u,
                    ScreenCount: 0u
                ),
                view: view,
                width: 300u
            );

            return block;
        }

        uint Flags(byte[] block) => BitConverter.ToUInt32(startIndex: ((int)parameters.BlockOffsetOf(member: SdfWorldPackage.GridFlags)), value: block);
        float Single(byte[] block, string member, int component = 0) => BitConverter.ToSingle(startIndex: (((int)parameters.BlockOffsetOf(member: member)) + (component * sizeof(float))), value: block);

        var building = Block(view: 0);
        var playing = Block(view: 1);

        Assert.Equal(expected: ((uint)Grid.Flags), actual: Flags(block: building));
        Assert.Equal(
            expected: (Grid.PlaneY, Grid.LineWidth, Grid.WorldPitch.Y, Grid.ObjectPitch.Y, Grid.ObjectPatchRadius),
            actual: (Single(block: building, member: SdfWorldPackage.GridPlaneY), Single(block: building, member: SdfWorldPackage.GridLineWidth), Single(block: building, component: 1, member: SdfWorldPackage.GridWorldPitch), Single(block: building, component: 1, member: SdfWorldPackage.GridObjectPitch), Single(block: building, member: SdfWorldPackage.GridObjectPatchRadius))
        );
        Assert.Equal(
            expected: (Grid.WorldOrigin, Grid.WorldFrame),
            actual: (
                new Vector3(
                    x: Single(block: building, member: SdfWorldPackage.GridWorldOrigin),
                    y: Single(block: building, component: 1, member: SdfWorldPackage.GridWorldOrigin),
                    z: Single(block: building, component: 2, member: SdfWorldPackage.GridWorldOrigin)
                ),
                new Quaternion(
                    w: Single(block: building, component: 3, member: SdfWorldPackage.GridWorldFrame),
                    x: Single(block: building, member: SdfWorldPackage.GridWorldFrame),
                    y: Single(block: building, component: 1, member: SdfWorldPackage.GridWorldFrame),
                    z: Single(block: building, component: 2, member: SdfWorldPackage.GridWorldFrame)
                )
            )
        );
        Assert.Equal(expected: Quaternion.Identity, actual: new Quaternion(
            w: Single(block: playing, component: 3, member: SdfWorldPackage.GridWorldFrame),
            x: Single(block: playing, member: SdfWorldPackage.GridWorldFrame),
            y: Single(block: playing, component: 1, member: SdfWorldPackage.GridWorldFrame),
            z: Single(block: playing, component: 2, member: SdfWorldPackage.GridWorldFrame)
        ));
        Assert.Equal(expected: 0u, actual: Flags(block: playing));
    }
    [Fact]
    public void TheMeshInterfaceLaysOutTheWorldPassBlockMemberForMember() {
        static IReadOnlyList<ShaderInterfaceBlockMember> PassBlock(ShaderInterfaceLayout layout) =>
            layout.Groups.Single(predicate: static group => (group.Group == ShaderInterfaceGroup.Pass)).BlockMembers;

        Assert.Equal(
            actual: PassBlock(layout: SdfWorldInterfaces.MeshLayout),
            expected: PassBlock(layout: SdfWorldInterfaces.WorldLayout)
        );
    }
}
