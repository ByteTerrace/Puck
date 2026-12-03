using System.Numerics;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// The instances a bake lattice samples: the program ordinals of one bake group's instances
/// (<see cref="SdfMeshBakeGroup.InstanceIndices"/>), held as ascending, disjoint runs. The mask kernel
/// (<c>sdf-mesh-bake-mask.comp.hlsl</c>) sets exactly these instances' bits, reading the runs from the batch's point table
/// (<see cref="SdfMeshBakeBatch.PointRuns"/>, one run a row), so a lattice samples the instances whose instructions its
/// group's geometry hashed and its CPU excerpt reads, and no other instance riding its slot.
/// </summary>
public sealed class SdfMeshBakeSelection {
    private readonly int[] m_firsts;
    private readonly int[] m_counts;

    /// <summary>Gets the selection of no instance: the world group's, whose lattices sample the segments no instance
    /// owns.</summary>
    public static SdfMeshBakeSelection None { get; } = new(firsts: [], counts: []);

    private SdfMeshBakeSelection(int[] firsts, int[] counts) {
        m_firsts = firsts;
        m_counts = counts;
        Rows = PackRows(firsts: firsts, counts: counts);
        Count = counts.Sum();
    }

    /// <summary>Gets the runs, one a point-table row: the run's first instance and its length in the row's first two lanes
    /// as exact float values, the other two zero, as every other row of the float table carries its numbers (an
    /// integer's bits would read as a subnormal float, which a device may flush). Every ordinal is below
    /// <see cref="SdfProgramBuilder.MaxInstances"/>, which a float holds exactly.</summary>
    public ReadOnlyMemory<Vector4> Rows { get; }
    /// <summary>Gets how many runs the selection holds.</summary>
    public int RunCount => m_firsts.Length;
    /// <summary>Gets how many instances the selection holds.</summary>
    public int Count { get; }

    /// <summary>Returns the selection of a run of instances.</summary>
    /// <param name="first">The run's first instance; non-negative.</param>
    /// <param name="count">The instances the run holds; zero selects none.</param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="first"/> or <paramref name="count"/> is
    /// negative, or the run ends past <see cref="SdfProgramBuilder.MaxInstances"/>.</exception>
    public static SdfMeshBakeSelection Run(int first, int count) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: first);
        ArgumentOutOfRangeException.ThrowIfNegative(value: count);

        return ((count == 0) ? None : new SdfMeshBakeSelection(firsts: [first], counts: [count]));
    }
    /// <summary>Returns the selection of a list of instances.</summary>
    /// <param name="instances">The program ordinals, strictly ascending.</param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="instances"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="instances"/> holds a negative ordinal or is not strictly
    /// ascending.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An ordinal reaches <see cref="SdfProgramBuilder.MaxInstances"/>.</exception>
    public static SdfMeshBakeSelection Of(IReadOnlyList<int> instances) {
        ArgumentNullException.ThrowIfNull(argument: instances);

        if (instances.Count == 0) { return None; }

        var firsts = new List<int>();
        var counts = new List<int>();

        for (var at = 0; (at < instances.Count); at++) {
            var instance = instances[at];

            if ((instance < 0) || ((at > 0) && (instance <= instances[(at - 1)]))) {
                throw new ArgumentException(message: $"A selection's instances are non-negative and strictly ascending; ordinal {instance} at {at} is not.", paramName: nameof(instances));
            }
            if ((at > 0) && (instance == (instances[(at - 1)] + 1))) {
                counts[^1]++;
            } else {
                firsts.Add(item: instance);
                counts.Add(item: 1);
            }
        }

        return new SdfMeshBakeSelection(firsts: [.. firsts], counts: [.. counts]);
    }

    /// <summary>Returns one run.</summary>
    /// <param name="index">The run's index, from zero to <see cref="RunCount"/>.</param>
    /// <returns>The run's first instance and the instances it holds.</returns>
    public (int First, int Count) RunAt(int index) => (m_firsts[index], m_counts[index]);
    /// <summary>Returns whether the selection holds an instance.</summary>
    /// <param name="instance">The instance's program ordinal.</param>
    /// <returns>Whether a run holds it.</returns>
    public bool Contains(int instance) {
        var at = Array.BinarySearch(array: m_firsts, value: instance);

        if (at >= 0) { return true; }
        at = (~at - 1);
        return ((at >= 0) && ((instance - m_firsts[at]) < m_counts[at]));
    }

    private static Vector4[] PackRows(int[] firsts, int[] counts) {
        var rows = new Vector4[firsts.Length];

        for (var run = 0; (run < rows.Length); run++) {
            if ((firsts[run] + counts[run]) > SdfProgramBuilder.MaxInstances) {
                throw new ArgumentOutOfRangeException(paramName: nameof(firsts), message: $"A selection's instances lie below {SdfProgramBuilder.MaxInstances}; a run ends at {firsts[run] + counts[run]}.");
            }
            rows[run] = new Vector4(x: firsts[run], y: counts[run], z: 0f, w: 0f);
        }

        return rows;
    }
}
