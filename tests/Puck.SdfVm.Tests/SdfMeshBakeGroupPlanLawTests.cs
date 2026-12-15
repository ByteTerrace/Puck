using System.Numerics;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
using Puck.Testing;
using Puck.Text;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// THE LAW: a plan made at one frame's transforms and refreshed at another's (<see cref="SdfMeshBakeGroup.Refresh{T}"/>)
/// holds, for every group the refresh names, the group the whole plan (<see cref="SdfMeshBakeGroup.Plan{T}"/>) makes at
/// the second frame's transforms, at the same place; a dynamic group the refresh does not name, and a static group whose
/// geometry reads no slot, stay as planned.
/// </summary>
public sealed class SdfMeshBakeGroupPlanLawTests {
    private static SdfMeshBakeGroup Create(int selector, bool dynamic) => new(dynamic: dynamic, selector: selector);

    private static (int Selector, SdfMeshGeometry Geometry, int Instances, int First, bool Glass, Vector3 Low, Vector3 High, string Poses) Shape(SdfMeshBakeGroup group) =>
        (group.Selector, group.Sealed, group.Instances, group.FirstInstance, group.Glass, group.Low, group.High, string.Join(separator: ',', values: group.PoseRows));

    [Fact]
    public void ACoarseFoldedGroupDoesNotInflatePastTheExterior() {
        // A jittered field carries a conservative step scale. A tier too coarse to hit
        // any stone has no crossing to measure it from, but still needs a closed mesh.
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new SdfMaterial(Albedo: Vector3.One));
        var parts = new List<SdfInstancePart>();
        for (var z = -2; z <= 2; z++) {
            for (var x = -2; x <= 2; x++) {
                var centre = new Vector3(x * 2.3f, 0, z * 2.3f);
                var bound = new Vector3(0.92f);
                parts.Add(new(SdfInstancePart.StaticSlot, centre - bound, centre + bound, 0.12f));
            }
        }
        var program = builder.BeginInstance(Vector3.Zero, 8.03f, parts: parts)
            .ResetPoint().CellJitter(new(2.3f, 100f, 2.3f), 0.3f, seed: 41, tumble: 0.12f, flavor: SdfNoiseFlavor.Blue)
            .PushField().Box(new(0.5f, 0.35f, 0.45f), 0.12f, material)
            .ResetPoint().Box(new(5.75f, 50f, 5.75f), 0f, material, SdfBlendOp.Intersection)
            .PopField().EndInstance().Build();
        var group = Assert.Single(SdfMeshBakeGroup.Plan(program, [], 520f, Create, tier: static _ => 12));
        var field = new SdfFieldEvaluator(SdfMeshAudit.Field(program, group), SdfFieldReading.Render);
        float Distance(Vector3 p) => SdfMeshAudit.Distance(field, p);

        using var run = new MeshBakeTestRun(new SdfMeshPathBake { PlannedTier = static _ => 12 });
        var frame = new SdfFrame(program, true, [], 0f) { FarDistance = 520f };
        TestLiveness.Until(reason: run.Bake.Describe, step: () => {
            _ = run.Dresser.Dress(frame);
            if (run.Bake.TryTake(run.Bake.Program, out var batch)) {
                var lattice = Assert.Single(batch.Lattices);
                var bytes = new byte[batch.OutputBytes];
                var step = lattice.TapSpacing;
                if (lattice.Searches) {
                    _ = lattice.Search(bytes, SdfMeshBakeTaps.Probe(Distance, step));
                } else {
                    for (var i = 0; i < lattice.Samples; i++) {
                        var p = lattice.SampleAt(i);
                        var gradient = lattice.Gradients ? SdfMeshBakeTaps.Gradient(Distance, p, step) : Vector3.Zero;
                        lattice.WriteSample(bytes, i, Distance(p), material, gradient);
                    }
                }
                run.Bake.Complete(batch, bytes);
            }
            return !run.Bake.Pending;
        });
        var mesh = Assert.Single(run.Dresser.Dress(frame).DressedDraws()).Mesh;
        var audit = SdfMeshAudit.Audit(mesh, field, [], new());
        Assert.Equal(0, audit.OpenEdges);
        Assert.Equal(0, audit.NonManifoldEdges);
        Assert.Equal(0, audit.Flipped);
        Assert.True(mesh.PositionHigh.Y < 5f && mesh.PositionLow.Y > -5f, $"{mesh.PositionLow}..{mesh.PositionHigh}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AClampedUnionKeepsTheThinBeamUnderItsSlab(bool partOnly) {
        // One member's loose bound exceeds the reach. Its thin beam can still lie between the
        // slab's coarse rows. Preserve it whether known as a box in the field or a declared part.
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new SdfMaterial(Albedo: Vector3.One));
        var slab = new Vector3(2f, 0.1f, 2f);
        var centre = new Vector3(0f, -0.25f, 0.155f);
        var beam = new Vector3(1f, 0.35f, 0.003f);
        _ = builder.BeginBakeUnion();
        _ = builder.BeginInstance(Vector3.Zero, 3f).ResetPoint().Box(slab, 0f, material).EndInstance();
        _ = builder.BeginInstance(Vector3.Zero, 6f,
            parts: partOnly ? [new SdfInstancePart(Low: centre - beam, High: centre + beam, Detail: 0f, Slot: SdfInstancePart.StaticSlot)] : null)
            .ResetPoint().Translate(centre).Box(beam, 0f, material, detail: partOnly).EndInstance();
        _ = builder.EndBakeUnion();
        var program = builder.Build();
        Assert.True(Assert.Single(SdfMeshBakeGroup.Plan(program, [], 4f, Create)).Clamped);

        using var run = new MeshBakeTestRun(new SdfMeshPathBake { PlannedTier = MeshBakeTestRun.PlannedTier });
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 4f };
        while (true) {
            var batch = run.TakeOffered(frame);
            var lattice = Assert.Single(batch.Lattices);
            Assert.True(lattice.Origin.Y < centre.Y - beam.Y, $"The lattice clips the beam at {lattice.Origin.Y}");
            if (lattice.Slab >= 0) {
                Assert.True(lattice.Origin.Y > -1f);
                break;
            }

            var bytes = new byte[batch.OutputBytes];
            for (var i = 0; i < lattice.Samples; i++) {
                var p = lattice.SampleAt(i);
                var value = MathF.Min(Box(p, slab), Box(p - centre, beam));
                lattice.WriteSample(bytes, i, value, material, Vector3.Zero);
            }
            run.Bake.Complete(batch, bytes);
        }

        static float Box(Vector3 point, Vector3 half) {
            var d = Vector3.Abs(point) - half;
            return Vector3.Max(d, Vector3.Zero).Length() + MathF.Min(0f, MathF.Max(d.X, MathF.Max(d.Y, d.Z)));
        }
    }

    [Fact]
    public void CopiesOfOneUnionShareAShapeWhateverTheirPaletteOrEmissionOrder() {
        // One copy of two boxes at x = +-0.45 of one material: emitted left first with the palette's first id, or right
        // first after another registration took that id.
        static UInt128 Shape(bool leftFirst, int idsBefore) {
            var builder = new SdfProgramBuilder();

            for (var index = 0; (index < idsBefore); index++) { _ = builder.AddMaterial(new SdfMaterial(Albedo: Vector3.Zero)); }

            var material = builder.AddMaterial(new SdfMaterial(Albedo: Vector3.One));

            _ = builder.BeginBakeUnion();
            foreach (var x in (leftFirst ? new[] { -0.45f, 0.45f } : [0.45f, -0.45f])) {
                _ = builder.BeginInstance(new Vector3(x, 0f, 0f), 0.5f).ResetPoint().Translate(new Vector3(x, 0f, 0f)).Box(new Vector3(0.25f), 0f, material).EndInstance();
            }
            _ = builder.EndBakeUnion();

            return Assert.Single(SdfMeshBakeGroup.Plan(builder.Build(), [], 50f, Create)).Shape;
        }

        Assert.Equal(Shape(leftFirst: true, idsBefore: 0), Shape(leftFirst: false, idsBefore: 4));
    }

    [Fact]
    public void GlyphEligibilityFollowsItsStaticDynamicOrWorldGroup() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new SdfMaterial(Albedo: Vector3.One));
        var atlas = new FontAtlas(FontAtlasKind.Mtsdf, "test://glyph", 32, 8, 2, 2, default, [], []);
        void Glyph(int? slot = null) {
            _ = builder.ResetPoint();
            if (slot is { } dynamicSlot) { _ = builder.TransformDynamic(dynamicSlot); }
            _ = builder.Glyph(atlas, Vector2.Zero, Vector2.One, 0.5f, 0.5f, 0.02f, 0.25f, material);
        }

        // World text, a static union with text, a plain static group, and separate dynamic text/plain groups.
        Glyph();
        _ = builder.BeginBakeUnion();
        _ = builder.BeginInstance(Vector3.Zero, 1f).ResetPoint().Sphere(0.5f, material).EndInstance();
        _ = builder.BeginInstance(Vector3.Zero, 1f);
        Glyph();
        _ = builder.EndInstance();
        _ = builder.EndBakeUnion();
        _ = builder.BeginInstance(Vector3.Zero, 1f).ResetPoint().Sphere(0.5f, material).EndInstance();
        _ = builder.BeginInstanceDynamic(0, Vector3.Zero, 1f);
        Glyph(slot: 0);
        _ = builder.EndInstance();
        _ = builder.BeginInstanceDynamic(1, Vector3.Zero, 1f).ResetPoint().TransformDynamic(1).Sphere(0.5f, material).EndInstance();
        var program = builder.Build();
        DynamicTransform[] transforms = [new(Vector3.Zero, Quaternion.Identity), new(Vector3.Zero, Quaternion.Identity)];
        var groups = SdfMeshBakeGroup.Plan(program, transforms, 50f, Create);
        Assert.True(Assert.Single(groups, static group => group.IsWorld).Geometry.ContainsGlyph);
        Assert.True(Assert.Single(groups, static group => !group.Dynamic && group.FirstInstance == 0).Geometry.ContainsGlyph);
        Assert.False(Assert.Single(groups, static group => !group.Dynamic && group.FirstInstance == 2).Geometry.ContainsGlyph);
        Assert.True(Assert.Single(groups, static group => group.Dynamic && group.Slot == 0).Geometry.ContainsGlyph);
        Assert.False(Assert.Single(groups, static group => group.Dynamic && group.Slot == 1).Geometry.ContainsGlyph);
        Assert.Equal(2, SdfMeshBakeGroup.Refresh(groups, program, transforms, 50f, static group => (group.Dynamic || group.Geometry.ReadsSlots), Create, SdfSampledSet.Empty));
        Assert.True(Assert.Single(groups, static group => group.Dynamic && group.Slot == 0).Geometry.ContainsGlyph);
        Assert.False(Assert.Single(groups, static group => group.Dynamic && group.Slot == 1).Geometry.ContainsGlyph);
    }

    [Fact]
    public void AGlyphGroupKeysTheContentOfTheAtlasPixelsItSamples() {
        static FontAtlas Atlas(byte alpha) => new(FontAtlasKind.Mtsdf, "test://glyph", 32, 8, 2, 2, default, [], [],
            new FontAtlasImageData(rgbaPixels: [0, 0, 0, alpha, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 0], height: 2, width: 2));
        static IReadOnlyList<SdfMeshBakeGroup> Plan(FontAtlas atlas) {
            var builder = new SdfProgramBuilder();
            var material = builder.AddMaterial(new SdfMaterial(Albedo: Vector3.One));

            _ = builder.BeginInstance(Vector3.Zero, 1f).ResetPoint().Glyph(atlas, Vector2.Zero, Vector2.One, 0.5f, 0.5f, 0.02f, 0.25f, material).EndInstance();
            _ = builder.BeginInstance(Vector3.Zero, 1f).ResetPoint().Sphere(0.5f, material).EndInstance();
            _ = builder.BeginInstanceDynamic(0, Vector3.Zero, 1f).ResetPoint().TransformDynamic(0).Glyph(atlas, Vector2.Zero, Vector2.One, 0.5f, 0.5f, 0.02f, 0.25f, material).EndInstance();
            return SdfMeshBakeGroup.Plan(builder.Build(), [new DynamicTransform(Vector3.Zero, Quaternion.Identity)], 50f, Create);
        }
        static SdfMeshGeometry[] Keys(IReadOnlyList<SdfMeshBakeGroup> groups, bool glyphs) =>
            [.. groups.Where(group => (group.Geometry.ContainsGlyph == glyphs)).Select(static group => group.Sealed)];

        var first = Plan(atlas: Atlas(alpha: 0));
        var other = Plan(atlas: Atlas(alpha: 128));
        var same = Plan(atlas: Atlas(alpha: 0));

        // The pixels decide a glyph group's key by their content, and only a glyph group's.
        Assert.Equal(2, Keys(groups: first, glyphs: true).Length);
        Assert.Equal(Keys(groups: first, glyphs: true), Keys(groups: same, glyphs: true));
        Assert.All(Keys(groups: first, glyphs: true).Zip(Keys(groups: other, glyphs: true)), static pair => Assert.NotEqual(pair.First, pair.Second));
        Assert.Equal(Keys(groups: first, glyphs: false), Keys(groups: other, glyphs: false));

        // A retained emission replayed into a cleared builder (the static placements' cache) carries its glyphs' pixels.
        var replaying = new SdfProgramBuilder();
        var plain = replaying.AddMaterial(new SdfMaterial(Albedo: Vector3.One));
        var mark = replaying.MarkEmission();

        _ = replaying.BeginInstance(Vector3.Zero, 1f).ResetPoint().Glyph(Atlas(alpha: 128), Vector2.Zero, Vector2.One, 0.5f, 0.5f, 0.02f, 0.25f, plain).EndInstance();
        var retained = replaying.RetainEmission(mark);
        var emitted = replaying.Build().GlyphAtlas;

        replaying.Clear();
        _ = replaying.AddMaterial(new SdfMaterial(Albedo: Vector3.One));
        Assert.Equal(0UL, replaying.Build().GlyphAtlas);
        replaying.AppendEmission(retained);
        Assert.NotEqual(0UL, emitted);
        Assert.Equal(emitted, replaying.Build().GlyphAtlas);

        // One atlas binds for a program, so glyphs of two atlas images refuse to share one.
        var mixed = new SdfProgramBuilder();
        var white = mixed.AddMaterial(new SdfMaterial(Albedo: Vector3.One));

        _ = mixed.ResetPoint().Glyph(Atlas(alpha: 0), Vector2.Zero, Vector2.One, 0.5f, 0.5f, 0.02f, 0.25f, white);
        _ = Assert.Throws<InvalidOperationException>(() => mixed.ResetPoint().Glyph(Atlas(alpha: 128), Vector2.Zero, Vector2.One, 0.5f, 0.5f, 0.02f, 0.25f, white));
    }

    [Fact]
    public void ARefreshedPlanHoldsTheWholePlanOfTheGroupsItNames() {
        var builder = new SdfProgramBuilder();
        var white = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
        var red = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitX));

        // A world segment reading slot 1, then static runs and unions interleaved with two dynamic slots' instances, each
        // chain also reading slot 0's pose, and a static instance that reads slot 0.
        _ = builder.ResetPoint().TransformDynamic(slot: 1).Box(halfExtents: new Vector3(x: 4f, y: 0.1f, z: 4f), material: white, round: 0f);

        for (var index = 0; (index < 6); index++) {
            if ((index % 3) == 1) {
                _ = builder.BeginInstanceDynamic(slot: (index % 2), boundOffset: Vector3.UnitY, boundRadius: 0.6f)
                    .ResetPoint().TransformDynamic(slot: (index % 2)).Sphere(material: red, radius: 0.5f)
                    .ResetPoint().TransformDynamic(slot: 0).Sphere(material: white, radius: 0.25f).EndInstance();
            }

            if ((index % 3) == 1) { _ = builder.BeginBakeUnion(); }
            _ = builder.BeginInstance(boundCenter: new Vector3(x: index, y: 0f, z: 0f), boundRadius: 0.6f)
                .ResetPoint().Translate(offset: new Vector3(x: index, y: 0f, z: 0f)).Sphere(material: (((index % 2) == 0) ? white : red), radius: 0.5f)
                .EndInstance();
            if ((index % 3) == 2) { _ = builder.EndBakeUnion(); }
        }

        _ = builder.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 2f)
            .ResetPoint().TransformDynamic(slot: 0).Sphere(material: white, radius: 0.5f).EndInstance();

        var program = builder.Build();
        static DynamicTransform[] At(float shift) => [
            new(Orientation: Quaternion.CreateFromYawPitchRoll(yaw: shift, pitch: 0f, roll: 0f), Position: new Vector3(x: (1f + shift), y: 2f, z: 3f)),
            new(Orientation: Quaternion.CreateFromYawPitchRoll(yaw: (0.5f + shift), pitch: 0f, roll: 0f), Position: (Vector3.UnitY * (1f + shift))),
        ];
        var late = At(shift: 0.75f);
        var whole = SdfMeshBakeGroup.Plan(create: Create, farDistance: 50f, program: program, transforms: late);
        var refreshed = SdfMeshBakeGroup.Plan(create: Create, farDistance: 50f, program: program, transforms: At(shift: 0f));
        var planned = refreshed.ToArray();
        // The caller names a dynamic group of another slot than 0 and a static group whose geometry reads a slot.
        var count = SdfMeshBakeGroup.Refresh(
            create: Create,
            farDistance: 50f,
            groups: refreshed,
            program: program,
            sampled: SdfSampledSet.Empty,
            stale: static group => (group.Dynamic ? (group.Slot != 0) : group.Geometry.ReadsSlots),
            transforms: late
        );

        Assert.Contains(collection: whole, filter: static group => group.IsWorld);
        Assert.Contains(collection: whole, filter: static group => (group.Instances > 1));
        Assert.Equal(expected: whole.Count, actual: refreshed.Count);
        // The world group, slot 1's group and the static group reading slot 0.
        Assert.Equal(expected: 3, actual: count);

        for (var index = 0; (index < whole.Count); index++) {
            var stays = ((whole[index].Dynamic && (whole[index].Slot == 0)) || (!whole[index].Dynamic && !planned[index].Geometry.ReadsSlots));

            Assert.Equal(expected: Shape(group: (stays ? planned[index] : whole[index])), actual: Shape(group: refreshed[index]));
            Assert.Equal(expected: stays, actual: ReferenceEquals(objA: planned[index], objB: refreshed[index]));
        }

        // A static group reading no slot plans alike at both transforms; the dynamic group of slot 0 does not.
        Assert.Contains(collection: Enumerable.Range(start: 0, count: whole.Count), filter: index => (!whole[index].Dynamic && !planned[index].Geometry.ReadsSlots && (Shape(group: whole[index]) == Shape(group: planned[index]))));
        Assert.Contains(collection: Enumerable.Range(start: 0, count: whole.Count), filter: index => (whole[index].Dynamic && (whole[index].Slot == 0) && (Shape(group: whole[index]) != Shape(group: planned[index]))));
    }
}
