using System.Numerics;

using Puck.Cli.Mesh;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.World;
using Puck.World.Authoring;
using Puck.World.Client;
using Xunit;

namespace Puck.Cli.Worlds.Tests.Mesh;

public sealed class SourceTileSeamLawTests {
    [Fact]
    public void EveryMixedRungClosesAcrossTheRelievedWall() {
        // Two tiles of the standard terrain relief meet at x = 0. A tilted slab
        // exposes a crest and an underside, so a downward skirt cannot pass.
        var relief = new CreationNoiseDocument(Amplitude: 4f, Frequency: 0.02f, Octaves: 6);
        var centre = new Vector3(0, 100, 100);
        var tilt = Quaternion.CreateFromYawPitchRoll(0.31f, 0.47f, 0.29f);
        var wall = new ShapeDocument(0, "wall", SdfSolidPrimitive.Box, Vector3.Zero,
            tilt, new Vector3(112, 14, 10), 0, SdfBlendOp.Union, 0, 0);
        var canonical = CreationCanonicalizer.Canonicalize(new CreationDocument(CreationDocument.CurrentSchema, "ridge",
            [new PaletteEntryDocument("#AAAAAA", null, null, null)], [wall], null) { Noise = relief });
        var prototype = new WorldPrototype("ridge", canonical.Document, canonical.Hash);
        var placement = new WorldPlacement("ridge", prototype.Id, centre, 0f, 1f);
        var definition = new WorldDefinition(CreationsRaw: [prototype], PlacementsRaw: new WorldPlacementsSection(Rows: [placement]));
        var builder = new SdfProgramBuilder();
        WorldPlacementStamper.EmitStatic(builder, definition, definition.Creations, definition.Placements);
        var program = builder.Build();
        var frame = new SdfFrame(program, true, [], 0f) { FarDistance = 1000f };
        SdfMeshBakeGroup[] Plan(int left, int right) => SdfMeshBakeGroup.Plan(program, [], frame.FarDistance,
            static (selector, dynamic) => new SdfMeshBakeGroup(selector, dynamic),
            tier: group => program.Instances[group.FirstInstance].Center.X < 0 ? left : right).OrderBy(group => group.Low.X).ToArray();
        var groups = Plan(0, 0);
        Assert.Equal(2, groups.Length);
        var fields = groups.ToDictionary(group => group.Selector, group => SdfMeshAudit.Field(program, group));
        var spacing = relief.DetailSpacing();
        Assert.Equal(1.5625f, spacing);
        var fine = groups.Min(group => group.FinestTier);
        var coarse = groups.Max(group => group.CoarsestTier);
        Assert.True(coarse > fine);
        Assert.All(groups, group => {
            Assert.Equal(fine, group.FinestTier);
            Assert.Equal(coarse, group.CoarsestTier);
            Assert.InRange(group.FloorTier, fine + 1, coarse - 1);
        });
        var leftCoarse = Plan(coarse, fine);
        var rightCoarse = Plan(fine, coarse);
        Assert.Equal(groups[0].Sealed, rightCoarse[0].Sealed);
        Assert.Equal(groups[1].Sealed, leftCoarse[1].Sealed);
        Assert.NotEqual(groups[0].Sealed, leftCoarse[0].Sealed);
        Assert.NotEqual(groups[1].Sealed, rightCoarse[1].Sealed);
        var profiles = new Dictionary<(int Side, int Tier, int Axis), Slice[]>();
        for (var tier = coarse; tier >= fine; tier--) {
            var meshes = MeshCpuBake.Bake(frame, fields, tier: _ => tier, surfaceOnly: true);
            foreach (var (group, side) in groups.Select((group, side) => (group, side))) {
                Assert.True(meshes.TryGetValue(group.Selector, out var mesh), $"missing side {side} tier {tier}");
                var (open, branched, _) = SdfMeshAudit.EdgeCounts(mesh);
                Assert.Equal((0, 0), (open, branched));
                if (tier <= SdfMeshTier.Finest(spacing)) {
                    var cell = mesh.BakeCell;
                    Assert.InRange(MathF.Max(cell.X, MathF.Max(cell.Y, cell.Z)), float.Epsilon, spacing);
                }
                using var held = mesh.Hold();
                var vertices = held.Positions.ToArray();
                for (var i = 0; i < vertices.Length; i++) {
                    vertices[i] = Vector3.Transform(vertices[i] - centre, Quaternion.Conjugate(tilt));
                }
                for (var axis = 0; axis < 3; axis++) {
                    // An axial ray starts well inside its own tile. The two transverse
                    // directions test whether either tile encloses the point on the strip.
                    var anchor = axis == 0 ? (side == 0 ? -24f : 24f) : 0f;
                    profiles.Add((side, tier, axis), Profile(vertices, held.Indices.Span, axis, anchor));
                }
            }
        }

        // The two selectors stand independently. Every ordered pairing is legal,
        // including either side remaining at its arrival tier during a flight.
        for (var left = fine; left <= coarse; left++) {
            for (var right = fine; right <= coarse; right++) {
                for (var axis = 0; axis < 3; axis++) {
                    var a = profiles[(0, left, axis)];
                    var b = profiles[(1, right, axis)];
                    for (var ray = 0; ray < a.Length; ray++) {
                        var covered = axis == 0
                            ? a[ray].ContainsAnchor && b[ray].ContainsAnchor && a[ray].High > b[ray].Low
                            : a[ray].ContainsAnchor || b[ray].ContainsAnchor;
                        if (!covered) { Assert.Fail($"tiers {left}/{right}, axis {axis}, ray {ray}: {a[ray]} and {b[ray]}"); }
                    }
                }
            }
        }
    }

    // Compare the nearest walls of the solid interval containing the anchor. Just
    // comparing the outermost hits would miss a split or disconnected component.
    private readonly record struct Slice(float Low, float High, int Before, int After) {
        public bool ContainsAnchor => Before != 0 && After != 0 && Math.Sign(Before) != Math.Sign(After);

        public Slice Include(float position, float anchor, int facing) =>
            position < anchor
                ? this with { Low = MathF.Max(Low, position), Before = Before + facing }
                : this with { High = MathF.Min(High, position), After = After + facing };
    }

    // Use the triangles the CPU audit actually reads. In wall coordinates, the 4 m
    // relief can never remove the central 8 m square. Look along the wall to test
    // physical overlap and across it in both directions through a 16 m seam strip.
    private static Slice[] Profile(Vector3[] vertices, ReadOnlySpan<uint> indices, int axis, float anchor) {
        var u = (axis + 1) % 3;
        var v = (axis + 2) % 3;
        var stepU = u == 0 ? 2f : 1f;
        var stepV = v == 0 ? 2f : 1f;
        var reach = Enumerable.Repeat(new Slice(float.NegativeInfinity, float.PositiveInfinity, 0, 0), 81).ToArray();
        for (var index = 0; index < indices.Length; index += 3) {
            var a = vertices[indices[index]];
            var b = vertices[indices[index + 1]];
            var c = vertices[indices[index + 2]];
            var low = Vector3.Min(a, Vector3.Min(b, c));
            var high = Vector3.Max(a, Vector3.Max(b, c));
            var firstU = Math.Max(-4, (int)MathF.Ceiling(low[u] / stepU));
            var firstV = Math.Max(-4, (int)MathF.Ceiling(low[v] / stepV));
            var lastU = Math.Min(4, (int)MathF.Floor(high[u] / stepU));
            var lastV = Math.Min(4, (int)MathF.Floor(high[v] / stepV));
            if (firstU > lastU || firstV > lastV) { continue; }
            var e = b - a;
            var f = c - a;
            var det = e[u] * f[v] - e[v] * f[u];
            if (det == 0f) { continue; }
            for (var row = firstU; row <= lastU; row++) {
                for (var col = firstV; col <= lastV; col++) {
                    var y = row * stepU - a[u];
                    var z = col * stepV - a[v];
                    var s = (y * f[v] - z * f[u]) / det;
                    var t = (z * e[u] - y * e[v]) / det;
                    if (s < 0 || t < 0 || s + t > 1f) { continue; }
                    var at = (row + 4) * 9 + col + 4;
                    var hit = a[axis] + s * e[axis] + t * f[axis];
                    reach[at] = reach[at].Include(hit, anchor, Math.Sign(det));
                }
            }
        }
        return reach;
    }
}
