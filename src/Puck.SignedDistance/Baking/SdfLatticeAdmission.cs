using System.Numerics;

namespace Puck.SignedDistance.Baking;

/// <summary>The reciprocal Lipschitz bound and spatial rounding allowance of a sampled field.
/// A default certificate keeps every query.</summary>
public readonly record struct SdfFieldCertificate(float StepScale, float Padding = 0f) {
    /// <summary>Whether this field provides a finite, positive scale.</summary>
    public bool Enabled => StepScale > 0f && float.IsFinite(StepScale) && Padding >= 0f;

    /// <summary>Bounds the signed value at a neighbour from a sample at the given distance.
    /// A positive bound must also clear the outward offset, in spatial units.</summary>
    public bool TryCertified(float sample, float distance, float offset, out float value) {
        var reach = (distance + Padding) / StepScale;
        value = sample > 0f ? sample - reach : sample + reach;
        return Enabled && float.IsFinite(sample) && (sample > 0f ? value * StepScale > offset : value < 0f);
    }
}

/// <summary>Which lattice cells a mesh bake admits as ones the surface can enter, by the field's local modulus over each
/// cell: the most the field changes between two points of the cell a radius apart, from the shapes and the reliefs that
/// reach the cell (<see cref="SdfAdmissionProfile"/>). A cell the surface enters has a point of value zero within the
/// radius of its nearest corner, so that corner reads no more than the modulus; a corner reading more proves the cell
/// empty. For a scope of shapes bound by <c>L_0</c> and a relief of slope <c>L_g</c> and amplitude <c>A</c>, clamped by
/// its pop's <c>1 / L_scope</c>, the modulus at <c>R</c> is <c>(L_0·R + min(L_g·R, 2·A)) / L_scope</c>, where a
/// unit-Lipschitz field's is <c>R</c>: a coarse cell beside a relieved wall admits by the relief's true swing rather than
/// its slope across the whole cell, and one its relief's masks hold at zero by its shapes' bound alone.</summary>
/// <remarks>Each instance joins the field by hard union (<see cref="SdfProgram.AdmissionOf"/> refuses any other), and its
/// surface lies inside its bound, so an instance whose bound misses a cell is positive across it: at a zero in the cell
/// the union's least operand reaching the cell is zero, and at a corner the union lies between that operand's value and
/// its own least, so the cell's modulus is the greatest of the reaching instances'. A cell no instance's bound meets
/// holds no surface, and reads the unit-Lipschitz radius, as every cell did before. The bounds hold the instances' world
/// axes, so the admission serves a lattice in world axes: a static group's. Not thread-safe: a lattice's planning or a
/// search's narrowing owns its admission.</remarks>
public sealed class SdfLatticeAdmission {
    private readonly SdfAdmissionProfile[] m_profiles;
    // The moduli already walked, by profile, reliefs, closing boundary and radius: a lattice asks a few patterns of each.
    private readonly Dictionary<(int Profile, ulong Reliefs, bool Boundary, float Radius), float> m_reaches = [];

    private SdfLatticeAdmission(SdfAdmissionProfile[] profiles) => m_profiles = profiles;

    /// <summary>Returns the admission of a field made of a program's static instances, joined by hard union.</summary>
    /// <param name="program">The program the instances stand in.</param>
    /// <param name="instances">The instances' ordinals.</param>
    /// <returns>The admission; <see langword="null"/> for no instance, or where an active instance has no profile
    /// (<see cref="SdfProgram.AdmissionOf"/>), whose lattice admits by the unit-Lipschitz radius.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> or <paramref name="instances"/> is
    /// <see langword="null"/>.</exception>
    public static SdfLatticeAdmission? Of(SdfProgram program, IReadOnlyList<int> instances) {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: instances);
        if (instances.Count == 0) { return null; }

        var profiles = new List<SdfAdmissionProfile>(capacity: instances.Count);

        foreach (var instance in instances) {
            if (((uint)instance) >= ((uint)program.Instances.Count)) { return null; }
            // A parked instance joins nothing (the walk skips it).
            if (!program.Instances[instance].Active) { continue; }
            if (program.AdmissionOf(instance: instance) is not { } profile) { return null; }
            profiles.Add(item: profile);
        }

        return ((profiles.Count == 0) ? null : new SdfLatticeAdmission(profiles: [.. profiles]));
    }

    /// <summary>Returns the field's modulus at a radius over a box: the greatest modulus of the instances whose bounds
    /// meet it, each counting the reliefs that reach the box and its closing box where the box meets that box's
    /// boundary; the radius itself where no instance's bound meets the box.</summary>
    /// <param name="low">The box's least corner, in world axes.</param>
    /// <param name="high">The box's greatest corner.</param>
    /// <param name="radius">The distance, in world units.</param>
    /// <returns>The modulus, in field units.</returns>
    public float Reach(Vector3 low, Vector3 high, float radius) {
        var reach = radius;
        var met = false;

        for (var index = 0; (index < m_profiles.Length); index++) {
            var profile = m_profiles[index];

            if (!Overlaps(low: low, high: high, otherLow: profile.Bound.Low, otherHigh: profile.Bound.High)) { continue; }

            var reliefs = 0UL;
            var held = profile.Reliefs;

            for (var relief = 0; (relief < Math.Min(val1: held.Length, val2: SdfAdmissionProfile.MaskedReliefs)); relief++) {
                if (held[relief].Reaches(high: high, low: low)) { reliefs |= (1UL << relief); }
            }

            // A box the closing box holds strictly inside reads it negative throughout, where it changes no zero.
            var boundary = ((profile.ClosingBox is { } box) && Overlaps(high: high, low: low, otherHigh: box.High, otherLow: box.Low) &&
                !((low.X > box.Low.X) && (low.Y > box.Low.Y) && (low.Z > box.Low.Z) && (high.X < box.High.X) && (high.Y < box.High.Y) && (high.Z < box.High.Z)));
            var key = (index, reliefs, boundary, radius);

            if (!m_reaches.TryGetValue(key: key, value: out var value)) {
                value = profile.Reach(closingBoundary: boundary, radius: radius, reliefs: reliefs);
                m_reaches.Add(key: key, value: value);
            }

            reach = (met ? MathF.Max(x: reach, y: value) : value);
            met = true;
        }

        return reach;
    }

    /// <summary>Returns the reach over each block of a lattice's cells: the modulus at <paramref name="radius"/> over the
    /// block's box, which bounds every cell of it, read once a block as it is first asked.</summary>
    /// <param name="origin">The lattice's first sample, in world axes.</param>
    /// <param name="cell">The lattice's spacing.</param>
    /// <param name="cells">The cells along each axis.</param>
    /// <param name="radius">The distance a cell's corner is from the surface it holds, at most: half its diagonal.</param>
    /// <returns>The reaches.</returns>
    public SdfAdmissionReach Cells(Vector3 origin, Vector3 cell, (int X, int Y, int Z) cells, float radius) =>
        new(admission: this, cell: cell, cells: true, counts: cells, origin: origin, radius: radius);

    /// <summary>Returns the reach over each block of a lattice's samples, for the surface within
    /// <paramref name="radius"/> of a sample: the modulus at the radius over the block's samples' box widened by it.</summary>
    /// <param name="origin">The lattice's first sample, in world axes.</param>
    /// <param name="cell">The lattice's spacing.</param>
    /// <param name="samples">The samples along each axis.</param>
    /// <param name="radius">The distance from a sample within which the surface is asked for.</param>
    /// <returns>The reaches.</returns>
    public SdfAdmissionReach Samples(Vector3 origin, Vector3 cell, (int X, int Y, int Z) samples, float radius) =>
        new(admission: this, cell: cell, cells: false, counts: samples, origin: origin, radius: radius);

    private static bool Overlaps(Vector3 low, Vector3 high, Vector3 otherLow, Vector3 otherHigh) =>
        ((low.X <= otherHigh.X) && (high.X >= otherLow.X) && (low.Y <= otherHigh.Y) && (high.Y >= otherLow.Y) && (low.Z <= otherHigh.Z) && (high.Z >= otherLow.Z));
}

/// <summary>A lattice's admission reach (<see cref="SdfLatticeAdmission"/>) block by block, eight cells or samples a side:
/// a block's reach bounds every cell or sample in it, since fewer instances and reliefs reach a cell than its block and
/// the modulus only grows with them. Read lazily, by the lattice's one owning thread.</summary>
public sealed class SdfAdmissionReach {
    // A block's edge, as a shift: eight cells or samples.
    private const int BlockShift = 3;

    private readonly SdfLatticeAdmission m_admission;
    private readonly Vector3 m_origin;
    private readonly Vector3 m_cell;
    private readonly (int X, int Y, int Z) m_counts;
    private readonly float m_radius;
    private readonly bool m_cells;
    private readonly (int X, int Y, int Z) m_blocks;
    // Each block's reach, not a number until read.
    private readonly float[] m_reaches;

    internal SdfAdmissionReach(SdfLatticeAdmission admission, Vector3 origin, Vector3 cell, (int X, int Y, int Z) counts, float radius, bool cells) {
        m_admission = admission;
        m_origin = origin;
        m_cell = cell;
        m_counts = counts;
        m_radius = radius;
        m_cells = cells;
        m_blocks = (Blocks(count: counts.X), Blocks(count: counts.Y), Blocks(count: counts.Z));
        m_reaches = new float[((((long)m_blocks.X) * m_blocks.Y) * m_blocks.Z)];
        Array.Fill(array: m_reaches, value: float.NaN);
    }

    /// <summary>Returns the reach over the cell or the sample at a place.</summary>
    /// <param name="x">The cell's or sample's index along X.</param>
    /// <param name="y">Its index along Y.</param>
    /// <param name="z">Its index along Z.</param>
    /// <returns>The reach of its block.</returns>
    public float At(int x, int y, int z) {
        var (bx, by, bz) = ((x >> BlockShift), (y >> BlockShift), (z >> BlockShift));
        var block = (bx + (m_blocks.X * (by + (m_blocks.Y * bz))));
        var reach = m_reaches[block];

        if (float.IsNaN(f: reach)) {
            var first = new Vector3(x: (bx << BlockShift), y: (by << BlockShift), z: (bz << BlockShift));
            // A block of cells spans its cells' corners; a block of samples spans its samples, widened by the radius.
            var last = new Vector3(
                x: (Math.Min(val1: ((bx + 1) << BlockShift), val2: m_counts.X) - (m_cells ? 0 : 1)),
                y: (Math.Min(val1: ((by + 1) << BlockShift), val2: m_counts.Y) - (m_cells ? 0 : 1)),
                z: (Math.Min(val1: ((bz + 1) << BlockShift), val2: m_counts.Z) - (m_cells ? 0 : 1))
            );
            var pad = new Vector3(value: (m_cells ? 0f : m_radius));

            reach = m_admission.Reach(high: ((m_origin + (last * m_cell)) + pad), low: ((m_origin + (first * m_cell)) - pad), radius: m_radius);
            m_reaches[block] = reach;
        }

        return reach;
    }

    private static int Blocks(int count) => Math.Max(val1: 1, val2: (((count + (1 << BlockShift)) - 1) >> BlockShift));
}
