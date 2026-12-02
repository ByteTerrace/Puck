using Puck.Maths;
using Puck.Physics.Fields;
using Puck.SignedDistance;
using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="WorldScatterFields.Stamp"/> of a region depends only on the lattice values
/// the region's candidates can sample. Over a seeded sequence of single-cell edits it equals the stamp a fresh instance
/// over the same values computes (no cached revision or region stamp survives into the oracle), stays put for an edit
/// far from the region's footprint, moves for an edit inside it, and wherever it stays put every sampled density is
/// unchanged.</summary>
public sealed class ScatterFieldStampLawTests {
    private const int Width = 24;
    private const int Depth = 20;
    // The program samples the row at the candidate's position moved by this offset, so a footprint is not the box itself.
    private static readonly (float X, float Z) Offset = (1.5f, -0.75f);

    private static FieldLatticeInput Input() => new(
        Lattice: new FieldLatticeTopology(CellSize: FixedQ4816.One, Depth: Depth, Layers: 1, Origin: FixedVector3.Zero, StepEveryTicks: 1, Width: Width),
        Fields: [new FieldDescriptorInput(Color: null, HeightScale: FixedQ4816.Zero, Initial: FixedQ4816.Zero, IsMedium: false,
            Maximum: FixedQ4816.FromInteger(value: 10), Minimum: FixedQ4816.Zero, Name: "height")],
        Paint: [],
        Reactions: []
    );
    private static SdfSpatialProgram Program() {
        var position = new SdfShadeExpression(Name: "sample.position", Op: "input");
        var offset = new SdfShadeExpression(Op: "constant", Type: SdfShadeType.Float3,
            Bits: [BitConverter.SingleToUInt32Bits(value: Offset.X), 0u, BitConverter.SingleToUInt32Bits(value: Offset.Z)]);
        var field = new SdfShadeExpression(Arguments: [new SdfShadeExpression(Arguments: [position, offset], Op: "+")], Name: "height", Op: "field");

        return SdfSpatialProgram.Of(definition: new SdfSpatialDefinition(Name: "stamp-law", Outputs: [new SdfSpatialOutput(Name: "density", Value: field)]));
    }
    private static FixedQ4816 Between(ref Pcg32XshRr rng, double low, double high) =>
        FixedQ4816.FromDouble(value: (low + ((high - low) * (rng.NextUInt32() / (double)uint.MaxValue))));

    [Fact]
    public void RegionStampsFollowOnlyTheValuesTheirFootprintsRead() {
        var program = Program();
        var rng = Pcg32XshRr.Create(state: 0x5CA7_7E25_0001UL, stream: 9UL);
        var raw = new long[Width * Depth];
        var checkpoint = new FieldLattice.Checkpoint(Raw: [raw]);
        var lattice = new FieldLattice(input: Input());
        var fields = new WorldScatterFields(regions: [("ground", lattice)]);
        var reader = fields.Bind(program: program);
        var regions = new SdfSpatialRegion[40];
        var samples = new FixedVector3[regions.Length][];
        var stamps = new ulong[regions.Length];
        var densities = new FixedQ4816[regions.Length][];

        // Values inside [0, 1], where the density output is not clamped, so a changed sample shows as a changed density.
        for (var cell = 0; (cell < raw.Length); cell++) { raw[cell] = Between(rng: ref rng, high: 1.0, low: 0.0).Value; }
        lattice.Restore(checkpoint: checkpoint);
        for (var index = 0; (index < regions.Length); index++) {
            var min = new FixedVector3(X: Between(rng: ref rng, high: (Width - 2.0), low: -2.0), Y: FixedQ4816.Zero, Z: Between(rng: ref rng, high: (Depth - 2.0), low: -1.0));
            var box = new FixedAabb(Maximum: min + new FixedVector3(X: Between(rng: ref rng, high: 3.0, low: 0.5), Y: FixedQ4816.One, Z: Between(rng: ref rng, high: 3.0, low: 0.5)), Minimum: min);

            regions[index] = new SdfSpatialRegion(Altitude: new FixedInterval(lower: box.Minimum.Y, upper: box.Maximum.Y), Box: box, LocalBox: box,
                Rank: new FixedInterval(lower: FixedQ4816.Zero, upper: FixedQ4816.One), Seed: 7u, Slope: FixedInterval.FromPoint(value: FixedQ4816.Zero));
            samples[index] = new FixedVector3[8];
            densities[index] = new FixedQ4816[8];
            for (var sample = 0; (sample < 8); sample++) {
                samples[index][sample] = new FixedVector3(X: Between(rng: ref rng, high: (double)box.Maximum.X, low: (double)box.Minimum.X), Y: FixedQ4816.Zero,
                    Z: Between(rng: ref rng, high: (double)box.Maximum.Z, low: (double)box.Minimum.Z));
            }
        }
        FixedQ4816 Density(int region, int sample) => program.Density(fields: reader, context: new SdfSpatialContext(Altitude: FixedQ4816.Zero, CellId: 0UL,
            Curvature: FixedQ4816.Zero, Depth: FixedQ4816.Zero, Footprint: FixedQ4816.Zero, HasSurface: false, LocalPosition: samples[region][sample], Material: 0,
            Normal: FixedVector3.UnitY, Position: samples[region][sample], Rank: FixedQ4816.Zero, Seed: 7u, Slope: FixedQ4816.Zero, Up: FixedVector3.UnitY));
        for (var index = 0; (index < regions.Length); index++) {
            stamps[index] = fields.Stamp(program: program, region: in regions[index]);
            for (var sample = 0; (sample < 8); sample++) { densities[index][sample] = Density(region: index, sample: sample); }
        }
        var moved = 0;
        var claims = (Far: 0, Inside: 0);

        for (var step = 0; (step < 300); ++step) {
            var (x, z) = ((int)(rng.NextUInt32() % Width), (int)(rng.NextUInt32() % Depth));
            var before = raw[(z * Width) + x];
            var after = Between(rng: ref rng, high: 1.0, low: 0.0).Value;

            raw[(z * Width) + x] = after;
            lattice.Restore(checkpoint: checkpoint);
            var fresh = new FieldLattice(input: Input());

            fresh.Restore(checkpoint: checkpoint);
            var oracle = new WorldScatterFields(regions: [("ground", fresh)]);
            // The edited cell's centre, and its distance in cells outside each region's footprint (the box moved by the offset).
            var (cx, cz) = (x + 0.5, z + 0.5);

            for (var index = 0; (index < regions.Length); index++) {
                var where = $"step {step}, cell ({x}, {z}), region {index}";
                var stamp = fields.Stamp(program: program, region: in regions[index]);
                var box = regions[index].Box;
                var (lowX, highX) = (((double)box.Minimum.X) + Offset.X, ((double)box.Maximum.X) + Offset.X);
                var (lowZ, highZ) = (((double)box.Minimum.Z) + Offset.Z, ((double)box.Maximum.Z) + Offset.Z);
                var outside = Math.Max(val1: Math.Max(val1: (lowX - cx), val2: (cx - highX)), val2: Math.Max(val1: (lowZ - cz), val2: (cz - highZ)));

                Assert.True(condition: stamp == oracle.Stamp(program: program, region: in regions[index]), userMessage: $"the kept stamp disagreed with a fresh one at {where}");
                // A bilinear sample weighs the cells within one of it, so a centre two cells clear of the footprint is never read.
                if (outside > 2.0) {
                    claims.Far++;
                    Assert.True(condition: stamp == stamps[index], userMessage: $"an edit outside the footprint moved the stamp at {where}");
                }
                // Every cell whose centre lies inside the footprint clamped to the lattice is weighed by some sample there.
                var inside = ((cx >= Math.Max(val1: lowX, val2: 0.5)) && (cx <= Math.Min(val1: highX, val2: (Width - 0.5))) &&
                    (cz >= Math.Max(val1: lowZ, val2: 0.5)) && (cz <= Math.Min(val1: highZ, val2: (Depth - 0.5))));

                if (inside && (before != after)) {
                    claims.Inside++;
                    Assert.True(condition: stamp != stamps[index], userMessage: $"an edit inside the footprint left the stamp at {where}");
                }
                for (var sample = 0; (sample < 8); sample++) {
                    var density = Density(region: index, sample: sample);

                    Assert.True(condition: (stamp != stamps[index]) || (density == densities[index][sample]), userMessage: $"an unmoved stamp hid a changed density at {where}");
                    densities[index][sample] = density;
                }
                if (stamp != stamps[index]) { moved++; }
                stamps[index] = stamp;
            }
        }
        // Work proportional to the change: an edit moves the stamps of the few regions that read the cell.
        Assert.True(condition: (claims.Far > 1000) && (claims.Inside > 20) && (moved < ((300 * regions.Length) / 8)),
            userMessage: $"{claims.Far} far and {claims.Inside} inside claims checked, {moved} stamps moved");
    }
}
