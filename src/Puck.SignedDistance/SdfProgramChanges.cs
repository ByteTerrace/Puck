namespace Puck.SignedDistance;

/// <summary>What differs between two programs composed from segments (<see cref="SdfProgramSegments.Composition"/>): the
/// instance ordinals and the material ids of every segment only one of them holds. An instance outside
/// <see cref="Instances"/> is the same instance in both programs: the same instructions, materials, slots and bounds at
/// the same ordinal, though its instructions may stand at other words of the program, since a segment before it may have
/// come, gone or changed size. A material outside <see cref="Materials"/> is the same material at the same id, and a
/// dynamic-transform slot outside <see cref="Slots"/> is read by the same instances in both.</summary>
public sealed class SdfProgramChanges {
    /// <summary>The change between two programs that hold the same segments.</summary>
    public static readonly SdfProgramChanges None = new(instances: [], materials: [], slots: []);

    private SdfProgramChanges((int First, int End)[] instances, (int First, int End)[] materials, (int First, int End)[] slots) {
        Instances = instances;
        Materials = materials;
        Slots = slots;
    }

    /// <summary>Gets the changed instance ordinals as half-open ranges, ascending and neither touching nor overlapping.</summary>
    public IReadOnlyList<(int First, int End)> Instances { get; }
    /// <summary>Gets the changed material ids as half-open ranges, ascending and neither touching nor overlapping.</summary>
    public IReadOnlyList<(int First, int End)> Materials { get; }
    /// <summary>Gets the dynamic-transform slots the changed segments read, in either program, as half-open ranges,
    /// ascending and neither touching nor overlapping.</summary>
    public IReadOnlyList<(int First, int End)> Slots { get; }
    /// <summary>Gets whether nothing changed.</summary>
    public bool IsEmpty => ((Instances.Count == 0) && (Materials.Count == 0) && (Slots.Count == 0));

    /// <summary>Returns whether any instance ordinal in a half-open range changed.</summary>
    /// <param name="first">The first ordinal of the range.</param>
    /// <param name="end">The ordinal past the range's last.</param>
    /// <returns><see langword="true"/> when the range holds a changed instance.</returns>
    public bool TouchesInstances(int first, int end) => Touches(ranges: Instances, first: first, end: end);
    /// <summary>Returns whether any material id in a half-open range changed.</summary>
    /// <param name="first">The first id of the range.</param>
    /// <param name="end">The id past the range's last.</param>
    /// <returns><see langword="true"/> when the range holds a changed material.</returns>
    public bool TouchesMaterials(int first, int end) => Touches(ranges: Materials, first: first, end: end);
    /// <summary>Returns whether a changed segment reads any dynamic-transform slot in a half-open range.</summary>
    /// <param name="first">The first slot of the range.</param>
    /// <param name="end">The slot past the range's last.</param>
    /// <returns><see langword="true"/> when a changed segment reads a slot of the range.</returns>
    public bool TouchesSlots(int first, int end) => Touches(ranges: Slots, first: first, end: end);

    /// <summary>Returns the change across two steps, one after the other: everything either step changed.</summary>
    /// <param name="first">The earlier step.</param>
    /// <param name="second">The later step.</param>
    /// <returns>The union of the two.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="first"/> or <paramref name="second"/> is
    /// <see langword="null"/>.</exception>
    public static SdfProgramChanges Together(SdfProgramChanges first, SdfProgramChanges second) {
        ArgumentNullException.ThrowIfNull(argument: first);
        ArgumentNullException.ThrowIfNull(argument: second);
        if (first.IsEmpty) { return second; }
        if (second.IsEmpty) { return first; }
        return new SdfProgramChanges(
            instances: Coalesce(ranges: [.. first.Instances, .. second.Instances]),
            materials: Coalesce(ranges: [.. first.Materials, .. second.Materials]),
            slots: Coalesce(ranges: [.. first.Slots, .. second.Slots])
        );
    }

    // The change between the compositions two programs were linked from: the ranges of every segment only one holds.
    internal static SdfProgramChanges Between(SdfProgramSegments.Composition from, SdfProgramSegments.Composition to) {
        if (ReferenceEquals(objA: from, objB: to)) { return None; }

        var kept = new HashSet<SdfProgramBuilder.Segment>(collection: from.Segments, comparer: ReferenceEqualityComparer.Instance);
        var instances = new List<(int First, int End)>();
        var materials = new List<(int First, int End)>();
        var slots = new List<(int First, int End)>();

        foreach (var segment in to.Segments) {
            if (!kept.Contains(item: segment)) { Add(instances: instances, materials: materials, segment: segment, slots: slots); }
        }
        // The earlier composition's segments the later one dropped or emitted again.
        var held = new HashSet<SdfProgramBuilder.Segment>(collection: to.Segments, comparer: ReferenceEqualityComparer.Instance);

        foreach (var segment in from.Segments) {
            if (!held.Contains(item: segment)) { Add(instances: instances, materials: materials, segment: segment, slots: slots); }
        }
        return (((instances.Count == 0) && (materials.Count == 0) && (slots.Count == 0))
            ? None
            : new SdfProgramChanges(instances: Coalesce(ranges: instances), materials: Coalesce(ranges: materials), slots: Coalesce(ranges: slots)));
    }

    private static void Add(List<(int First, int End)> instances, List<(int First, int End)> materials, List<(int First, int End)> slots, SdfProgramBuilder.Segment segment) {
        if (segment.InstanceCount > 0) { instances.Add(item: (segment.InstanceBase, (segment.InstanceBase + segment.InstanceCount))); }
        if (segment.MaterialCount > 0) { materials.Add(item: (segment.MaterialBase, (segment.MaterialBase + segment.MaterialCount))); }
        slots.AddRange(collection: segment.Slots);
    }
    // The ranges sorted by start, with every two that touch or overlap made one.
    internal static (int First, int End)[] Coalesce(List<(int First, int End)> ranges) {
        ranges.Sort(comparison: static (left, right) => left.First.CompareTo(value: right.First));

        var count = 0;

        for (var index = 0; (index < ranges.Count); index++) {
            if ((count > 0) && (ranges[index].First <= ranges[(count - 1)].End)) {
                ranges[(count - 1)] = (ranges[(count - 1)].First, Math.Max(val1: ranges[(count - 1)].End, val2: ranges[index].End));
            } else {
                ranges[count++] = ranges[index];
            }
        }
        return [.. ranges[..count]];
    }
    // Whether [first, end) meets a range: the last range that begins before end is the only one that can.
    private static bool Touches(IReadOnlyList<(int First, int End)> ranges, int first, int end) {
        var (low, high) = (0, ranges.Count);

        while (low < high) {
            var middle = ((low + high) >>> 1);

            if (ranges[middle].First < end) { low = (middle + 1); } else { high = middle; }
        }
        return ((low > 0) && (ranges[(low - 1)].End > first) && (first < end));
    }
}
